"""Stage a clean, GitHub-ready FLUXFORM source export.

The public repository is assembled from an explicit allowlist - never by
copying the working tree.  Private state, generated distributions, embedded
runtimes and license-restricted checkpoints can never appear in the export
because they are not named here.

Usage:
    py -3.12 -B packaging/stage_publication.py --dest artifacts/publication/FLUXFORM
    py -3.12 -B packaging/stage_publication.py --verify artifacts/publication/FLUXFORM

Vendor sources default to the independently owned canonical development tree
at the repository-root vendor/.  Generated distribution junctions are never
authoritative input.  Inside an already-staged checkout, pass --vendor-src
vendor so the tool can re-stage itself (CI self-check).
"""
import argparse
import fnmatch
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
from datetime import datetime, timezone

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(Path(__file__).resolve().parent))
from privacy_markers import GENERIC_MARKERS, private_markers  # noqa: E402
DEFAULT_VENDOR = ROOT / "vendor"

# ---------------------------------------------------------------------------
# Allowlist: files copied verbatim (src_rel -> dst_rel, None keeps the name).
# ---------------------------------------------------------------------------
ROOT_FILES = [
    "chronotrix/README.md", "chronotrix/requirements.txt", "chronotrix/dependency-inventory.json",
    "chronotrix/worker.py",
    "chronotrix/media.py",
    "chronotrix/transform.py",
    "chronotrix/subjects.py",
    "chronotrix/checksubjects.py",
    "chronotrix/restyle.py",
    "AGENTS.md", "BUILDING.md", "Build.ps1", "Build-Portable.ps1",
    "README.txt", "THIRD-PARTY.txt", "THIRD_PARTY_NOTICES", "FLUXIDENTITY.md",
    "README.md", "CONTRIBUTING.md", "SECURITY.md", "LICENSE", "NOTICE",
    "FLUX-LIBERATION-REPORT.md", "FLUX-LIBERATION-II-REPORT.md",
    ".gitattributes",
    "ff-icon.ico", "ff-icon.png", "ff-icon_bg.png",
]

# Documentation moved under docs/ (src root file -> docs-relative name).
DOC_FILES = {
    "COSMETRIX-Implementation.md": "docs/COSMETRIX-Implementation.md",
    "HEARTLINK-Validation.md": "docs/HEARTLINK-Validation.md",
    "TUTORIAL-First-Transformation.md": "docs/TUTORIAL-First-Transformation.md",
}
REPORT_FILES = [
    "DEVIN-HANDOFF.md", "ENHANCEMENT-POLISH-Report.md",
    "IDENTITY-ASCENSION-Report.md", "LUXTRIX-Delivery.md",
    "PORTAL-Validation.md", "PRISMATIX-Delivery.md",
    "PRISMATIX-Reconciliation.md", "PRISMATIX2-Obsidian-Standard.md",
    "PRISMATIX-III-LIVING-OBSIDIAN.md",
]

# (src_rel, dst_rel, exclude_globs)
TREE_COPIES = [
    ("src", "src", ()),
    ("engine", "engine", ()),
    ("packaging", "packaging", ("portable-build.config.json", "update_zip_entries.ps1",
                                 "publication-markers.local.txt")),
    ("tests", "tests", ("generated",)),
    ("docs", "docs", ()),
    (".github", ".github", ()),
    ("voxtrix/worker", "voxtrix/worker", ()),
    ("voxtrix/native", "voxtrix/native", ("target",)),
    # Native virtual-camera source is publishable MIT-derived first-party work,
    # but NuGet package payloads and every local x64 build/intermediate tree are not.
    ("vcam", "vcam", ("x64", "packages", ".vs")),
]

GENERIC_EXCLUDES = ("__pycache__", "*.pyc", "*.pyo", "*.bak", ".DS_Store", "Thumbs.db")

# Restricted-checkpoint asset trees: only documentation/metadata may stage.
WEIGHTS_ONLY_DOC = {
    "voxtrix/worker/rvc_core/assets": ("*.json", "*.md", "*.txt"),
}

TEST_FIXTURES = ("art0.png", "art1.png", "art1-blemish.png")
# Repository screenshots are curated under docs/screenshots/ (source of truth,
# provenance recorded in docs/screenshots/README.md).  Untracked harness output
# such as audit-out/ is never scraped into the export.

# Images may only appear at these reviewed locations.
IMAGE_EXTS = {".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic"}
IMAGE_ALLOW = (
    "docs/screenshots/", "src/Resources/genesis/", "ff-icon.png", "ff-icon_bg.png",
    "tests/generated/art0.png", "tests/generated/art1.png", "tests/generated/art1-blemish.png",
)

# Machine-local strings rewritten in documentation/config text.  Never applied
# beneath vendor/ - that tree is hash-pinned and must stay bit-exact.
# Account-agnostic: no personal identifier needs to be written here.
_ACCOUNT = r"[^\\/\s\"'<>|:*?]+"
REWRITES = [
    (r"[A-Za-z]:[\\/]+Users[\\/]+" + _ACCOUNT + r"[\\/]+(?:OneDrive[\\/]+)?Desktop[\\/]+FLUXFORM", "<FLUXFORM-ROOT>"),
    (r"[A-Za-z]:[\\/]+Users[\\/]+" + _ACCOUNT, "<USER-HOME>"),
    (r"/c/Users/" + _ACCOUNT, "<USER-HOME>"),
    (r"OneDrive Desktop FLUXFORM", "Desktop FLUXFORM"),
    (r"C:[\\/]+Voice-Cloning", "<VOICE-MODELS>"),
    (r"C:[\\/]+myProjects", "<PRIVATE-PROJECTS>"),
    (r"C:[\\/]+dot\b", "<DOT-HOME>"),
    (r"C:[\\/]+Python315", "<PYTHON>"),
    (r"C:[\\/]+Temp[\\/]+fluxform-clean-test", "<CLEAN-TEST-TREE>"),
]
# vendor/ is hash-pinned; voxtrix/worker/rvc_core/ is upstream RVC source kept
# verbatim (its one upstream-author sample path is third-party, not ours).
PINNED_PREFIXES = ("vendor/", "voxtrix/worker/rvc_core/")
# These files define the marker patterns themselves - rewriting them would
# corrupt the very scans they perform.
REWRITE_EXEMPTIONS = ("packaging/stage_publication.py", "packaging/release_inventory.py",
                      "packaging/privacy_markers.py")

# Generic machine-path markers come from packaging/privacy_markers.py; private
# markers are derived at runtime from the current account, the
# FLUXFORM_PRIVATE_MARKERS variable and the untracked
# packaging/publication-markers.local.txt, so no personal identifier is ever
# committed.  Paths below may retain *generic* markers (hash-pinned vendor
# files, the scanners themselves); private markers are scanned in every file,
# binaries included, without exemption.
MARKER_EXEMPTIONS = (
    "vendor/", "packaging/release_inventory.py", "packaging/stage_publication.py",
    "packaging/privacy_markers.py",
)

FORBIDDEN_EXTS = {
    ".exe", ".dll", ".pyd", ".so", ".bin", ".pt", ".pth", ".ckpt",
    ".onnx", ".tflite", ".tar", ".zip", ".7z", ".whl", ".nupkg",
    ".lib", ".obj", ".pdb", ".exp", ".ilk", ".pyc", ".pyo",
    ".index", ".safetensors", ".npy", ".npz", ".h5", ".pb",
    # voice / camera media and recordings
    ".wav", ".flac", ".mp3", ".m4a", ".ogg", ".opus", ".aac", ".wma",
    ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv",
    # credentials, key material and shell shortcuts
    ".pem", ".key", ".pfx", ".p12", ".crt", ".cer", ".jks", ".keystore", ".env",
    ".lnk", ".url",
}
# Legitimate vendored binaries (BSD-licensed, required to build).
BINARY_EXEMPTIONS = ("voxtrix/native/vendor/opus/",)

FORBIDDEN_DIRS = {
    ".git", "node_modules", "runtime", "runtime-dev", "dist", "artifacts",
    "RELEASE", "recovery", "diagnostics", "audit-out", "faces", "settings",
    "identities", "recordings", "FLUXFORM.LIVE", "saved_models", "target",
    "repair", "references", "dist-check", "beautification-checkpoints",
    ".vs", ".vscode", ".idea", ".devin", ".claude", ".cursor", ".windsurf",
}
FORBIDDEN_DIR_GLOBS = ("voxtrix.backup-*", "*.junction-*")
# Personal state formats that must never stage regardless of location.
FORBIDDEN_NAME_GLOBS = ("identity-*.json", ".identity-*.tmp", "derma_targets.json",
                        "trachea_target.json", "portable-build.config.json",
                        "publication-markers.local.txt", ".env", ".env.*",
                        "id_rsa*", "id_ed25519*", "*.credentials*")

REQUIRED = [
    "README.md", "LICENSE", "NOTICE", "SECURITY.md", "CONTRIBUTING.md",
    "BUILDING.md", ".gitignore", ".gitattributes", "Build.ps1",
    "src/Portal.cs", "src/Assembly.cs", "engine/portal_worker.py",
    "engine/heartlink.py", "engine/portable_runtime.py",
    "engine/parameter_registry.json", "vendor/dot/LICENSE",
    "vendor/dot/src/dot/dot.py", "vendor/fluxrefine/rc3/source_hashes.json",
    "vendor/fluxrefine/rc3/update_hashes.json", "vendor/fluxrefine/rc3/restricted_gpen_hashes.json",
    "packaging/build_portable.py", "packaging/release_gate.py",
    "tests/validate_release.py", "voxtrix/worker/rvc_worker.py",
    "voxtrix/worker/model_assets.py",
    "voxtrix/worker/rvc_core/RVC_UPSTREAM_LICENSE",
    "voxtrix/worker/rvc_core/RMVPE_APACHE_LICENSE",
    "voxtrix/native/Cargo.toml", "profiles/Neutral.json",
    ".github/workflows/ci.yml", "packaging/privacy_markers.py",
    "docs/screenshots/README.md", "docs/RESPONSIBLE-USE.md",
    "vcam/Build-Vcam.ps1", "vcam/native/VCAMSAMPLE_UPSTREAM_LICENSE",
    "vcam/native/FluxformVcamSource/FluxformVcamSource.vcxproj",
]

GITIGNORE = """\
# FLUXFORM repository ignores.
# Private state, generated output and user-acquired artifacts never belong here.

packaging/portable-build.config.json
packaging/publication-markers.local.txt

# generated build output
dist/
artifacts/
*.zip
*.part*

# embedded / private runtime trees
runtime/
repair/
voxtrix/runtime-dev/
voxtrix/native/target/

# user-acquired checkpoints (see docs/GETTING-MODELS.md)
vendor/dot/saved_models/*
!vendor/dot/saved_models/README.md
voxtrix/worker/rvc_core/assets/**/*.bin
voxtrix/worker/rvc_core/assets/**/*.pt
voxtrix/worker/rvc_core/assets/**/*.pth
voxtrix/worker/rvc_core/assets/**/*.onnx

# release-input voice payload binaries (not source-exported)
voxtrix/voices/**/*.pth
voxtrix/voices/**/*.index

# private user state
faces/
identities/
recordings/
settings/
diagnostics/
profiles/*.json
!profiles/Neutral.json

# private development artifacts
recovery/
audit-out/
FLUXFORM.LIVE/

# generated build assets (Build.ps1 stages them into dist/); repository
# screenshots live under docs/screenshots/
assets/

# test output (fixtures are whitelisted)
tests/generated/*
!tests/generated/art0.png
!tests/generated/art1.png
!tests/generated/art1-blemish.png
!tests/generated/.gitkeep

__pycache__/
*.pyc
*.pyo
*.bak
*.log
.DS_Store
Thumbs.db
.stage-manifest.json

# local editor / agent state
.vs/
.vscode/
.idea/
.devin/
"""

SAVED_MODELS_README = """\
# Model checkpoints live here (user-provided)

This directory is intentionally empty in the repository. FLUXFORM requires
five pinned checkpoints under this tree; each is verified by SHA-256 at
startup and a wrong file is refused.

See docs/GETTING-MODELS.md for the exact expected paths, hashes and lawful
acquisition notes, and docs/DEPENDENCY-ELIGIBILITY.md for why these
artifacts are user-acquired rather than distributed.
"""

RVC_ASSETS_README = """\
# VOXTRIX model assets live here (user-provided / verified download cache)

`pytorch_model.bin` (HuBERT/ContentVec extractor) and `rmvpe.pt` (RMVPE
pitch extractor) are intentionally absent from the repository. `rmvpe.pt` is
acquired only through `voxtrix/worker/model_assets.py` (or the packaged
`GET-VOXTRIX-MODELS.cmd` helper), which fetches the pinned RVC upstream mirror
artifact and verifies byte count plus SHA-256 before use. Acquire remaining
assets per docs/GETTING-MODELS.md; `ASSET_MANIFEST.json` records the pins.
"""

GENERATED = {
    ".gitignore": GITIGNORE,
    "vendor/dot/saved_models/README.md": SAVED_MODELS_README,
    "voxtrix/worker/rvc_core/assets/README.md": RVC_ASSETS_README,
}


def is_excluded(rel, patterns):
    name = rel.replace("\\", "/")
    base = name.rsplit("/", 1)[-1]
    return any(fnmatch.fnmatch(base, p) or fnmatch.fnmatch(name, p) for p in patterns)


def copy_tree(src, dst, extra_excludes, stats, dst_prefix=""):
    patterns = GENERIC_EXCLUDES + tuple(extra_excludes)
    for dirpath, dirnames, filenames in os.walk(src):
        dirnames[:] = [d for d in dirnames if not is_excluded(d, patterns)]
        for name in filenames:
            s = Path(dirpath) / name
            rel = s.relative_to(src).as_posix()
            if is_excluded(rel, patterns):
                continue
            t = Path(dst) / rel
            # weights trees: documentation/metadata only
            wkey = (dst_prefix + "/" + rel) if dst_prefix else rel
            for prefix, allowed in WEIGHTS_ONLY_DOC.items():
                if wkey.startswith(prefix) and not any(fnmatch.fnmatch(name, a) for a in allowed):
                    rel_is_allowed = False
                    break
            else:
                rel_is_allowed = True
            if not rel_is_allowed:
                continue
            copy_file(s, t, stats)


def rewrite_text(data, rel):
    """Rewrite machine-local strings outside hash-pinned trees."""
    norm = rel.replace("\\", "/")
    if norm.startswith(PINNED_PREFIXES) or norm in REWRITE_EXEMPTIONS:
        return data, []
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError:
        return data, []
    hits = []
    for pattern, repl in REWRITES + [(re.escape(m), "<PRIVATE>") for m in private_markers(ROOT)]:
        text, n = re.subn(pattern, repl, text)
        if n:
            hits.append(repl)
    return text.encode("utf-8"), hits


def copy_file(src, dst, stats):
    dst.parent.mkdir(parents=True, exist_ok=True)
    if src.is_symlink():
        raise RuntimeError("refusing to stage symlink: " + str(src))
    data = src.read_bytes()
    rel = dst.relative_to(DEST).as_posix() if DEST else dst.name
    data, hits = rewrite_text(data, rel)
    dst.write_bytes(data)
    stats["files"] += 1
    stats["bytes"] += len(data)
    if hits:
        stats["rewritten"].append(rel)


def check_stage(dest):
    """Post-stage verification; returns a list of violations."""
    dest = dest.resolve()
    violations = []
    files = []
    for dirpath, dirnames, filenames in os.walk(dest):
        dirnames[:] = [d for d in dirnames if d != ".git"]
        for name in filenames:
            p = Path(dirpath) / name
            rel = p.relative_to(dest).as_posix()
            files.append((p, rel))

    for p, rel in files:
        parts = rel.split("/")
        low = rel.lower()
        # forbidden directory segments (saved_models allowed only for README.md)
        for seg in parts[:-1]:
            if any(fnmatch.fnmatch(seg, g) for g in FORBIDDEN_DIR_GLOBS):
                violations.append("forbidden directory in export: " + rel)
            if seg in FORBIDDEN_DIRS:
                if seg == "saved_models" and parts[-1] == "README.md":
                    continue
                if seg == "saved_models" and rel.startswith("vendor/dot/saved_models/"):
                    violations.append("restricted checkpoint content: " + rel)
                else:
                    violations.append("forbidden directory in export: " + rel)
        ext = p.suffix.lower()
        if ext in FORBIDDEN_EXTS and not any(rel.startswith(b) for b in BINARY_EXEMPTIONS):
            violations.append("forbidden file type %s: %s" % (ext, rel))
        if p.is_symlink():
            violations.append("symlink staged: " + rel)
        if any(fnmatch.fnmatch(parts[-1].lower(), g) for g in FORBIDDEN_NAME_GLOBS):
            violations.append("private state file name: " + rel)
        if ext in IMAGE_EXTS and not any(rel == a or (a.endswith("/") and rel.startswith(a)) for a in IMAGE_ALLOW):
            violations.append("image outside reviewed locations: " + rel)
        # weights trees: documentation only
        if rel.startswith("voxtrix/worker/rvc_core/assets/") and ext not in (".json", ".md", ".txt"):
            violations.append("restricted voice asset: " + rel)
        if rel.startswith("vendor/dot/saved_models/") and parts[-1] != "README.md":
            violations.append("restricted model content: " + rel)
        if rel.startswith("vendor/dot/src/dot/gpen/") and not rel.startswith("vendor/dot/src/dot/gpen/retinaface/"):
            violations.append("permission-restricted GPEN implementation staged: " + rel)

    # sensitive marker scan.  Private (account-derived) markers: every file,
    # binaries included, UTF-8 and UTF-16LE.  Generic markers: text surfaces
    # outside the exemptions.
    names = private_markers(ROOT)
    private = [m.encode("utf-8").lower() for m in names] + [m.encode("utf-16-le").lower() for m in names]
    generic = [m.encode("utf-8") for m in GENERIC_MARKERS]
    for p, rel in files:
        try:
            data = p.read_bytes()
        except OSError:
            continue
        low = data.lower()
        if any(m in low for m in private):
            # never echo the private marker itself into logs or evidence
            violations.append("private account marker present in " + rel)
        if any(rel.startswith(w) for w in MARKER_EXEMPTIONS):
            continue
        if p.suffix.lower() in IMAGE_EXTS or p.suffix.lower() in (".ico", ".ttf", ".otf"):
            continue
        if len(data) > 64 * 1024 * 1024 or b"\x00" in data[:8192]:
            continue
        found = [m.decode("ascii") for m in generic if m.lower() in low]
        if found:
            violations.append("sensitive markers %s in %s" % (found, rel))

    for need in REQUIRED:
        if not (dest / need).is_file():
            violations.append("required file missing: " + need)

    if not (dest / "vendor" / "dot" / "saved_models" / "README.md").is_file():
        violations.append("vendor/dot/saved_models/README.md missing")
    if not (dest / "voxtrix" / "worker" / "rvc_core" / "assets" / "README.md").is_file():
        violations.append("rvc_core/assets/README.md missing")
    return violations, files


def stage(dest, vendor_src):
    if dest.exists():
        # Preserve .git so re-staging keeps repository history.
        for entry in dest.iterdir():
            if entry.name == ".git":
                continue
            if entry.is_dir() and not entry.is_symlink():
                shutil.rmtree(str(entry))
            else:
                entry.unlink()
    dest.mkdir(parents=True, exist_ok=True)
    stats = {"files": 0, "bytes": 0, "rewritten": []}

    for name in ROOT_FILES:
        src = ROOT / name
        if src.is_file():
            copy_file(src, dest / name, stats)
        else:
            print("warning: root file missing, skipped: " + name)

    for src_rel, dst_rel, extra in TREE_COPIES:
        src = ROOT / src_rel
        if not src.is_dir():
            print("warning: tree missing, skipped: " + src_rel)
            continue
        copy_tree(src, dest / dst_rel, extra, stats, dst_rel)

    # profiles: only the Neutral baseline ships
    copy_file(ROOT / "profiles" / "Neutral.json", dest / "profiles" / "Neutral.json", stats)

    # docs re-organization
    for src_name, dst_rel in DOC_FILES.items():
        src = ROOT / src_name
        if src.is_file():
            copy_file(src, dest / dst_rel, stats)
    for name in REPORT_FILES:
        src = ROOT / name
        if src.is_file():
            copy_file(src, dest / "docs" / "reports" / name, stats)
    for src in sorted(ROOT.glob("COMMERCIALIX_*.md")) + sorted(ROOT.glob("COMMERCIALIX_*.json")):
        copy_file(src, dest / "docs" / "commercialix" / src.name, stats)

    # test fixtures
    for name in TEST_FIXTURES:
        src = ROOT / "tests" / "generated" / name
        if src.is_file():
            copy_file(src, dest / "tests" / "generated" / name, stats)

    # vendored engine sources from the audited snapshot (no checkpoints)
    dot = vendor_src / "dot"
    for rel in ("LICENSE", "run_omnitrix.bat"):
        src = dot / rel
        if src.is_file():
            copy_file(src, dest / "vendor" / "dot" / rel, stats)
    for sub in ("configs", "scripts", "src"):
        src = dot / sub
        if src.is_dir():
            # DERMATRIX/TRACHEATRIX target files are machine-local personal
            # marks; build_portable.py strips them from shipped trees and they
            # must never be published either.
            copy_tree(src, dest / "vendor" / "dot" / sub,
                      ("dot.egg-info", "saved_models", "derma_targets.json",
                       "trachea_target.json", "dot/gpen/__init__.py",
                       "__init_paths.py", "align_faces.py", "face_enhancement.py",
                       "face_model"), stats,
                      "vendor/dot/" + sub)
    rc3 = vendor_src / "fluxrefine" / "rc3"
    if rc3.is_dir():
        copy_tree(rc3, dest / "vendor" / "fluxrefine" / "rc3", (), stats,
                  "vendor/fluxrefine/rc3")

    # generated repo-only files
    for rel, text in GENERATED.items():
        target = dest / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")
        stats["files"] += 1
        stats["bytes"] += len(text.encode("utf-8"))

    meta = {
        "staged_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "source_root": "<private working tree>",
        "vendor_src": "<audited vendor snapshot>",
        "files": stats["files"],
        "bytes": stats["bytes"],
        "rewritten": stats["rewritten"],
    }
    (dest / ".stage-manifest.json").write_text(json.dumps(meta, indent=1) + "\n", encoding="utf-8")
    return stats


def main():
    global DEST
    parser = argparse.ArgumentParser(description=__doc__,
                                   formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--dest", type=Path, help="export destination (created/replaced)")
    parser.add_argument("--verify", type=Path, metavar="DIR",
                        help="verify an existing export instead of staging")
    parser.add_argument("--vendor-src", type=Path, default=None,
                        help="vendor snapshot root (default: dist/PORTABLE/FLUXFORM/vendor; use 'vendor' inside a staged checkout)")
    args = parser.parse_args()

    if args.verify:
        dest = args.verify.resolve()
        DEST = dest
        if not dest.is_dir():
            print("error: not a directory: " + str(dest), file=sys.stderr)
            return 1
        violations, files = check_stage(dest)
        total = sum(p.stat().st_size for p, _ in files)
        print("export verification: %d files, %.1f MiB" % (len(files), total / 1048576))
        if violations:
            print("VIOLATIONS:")
            for v in violations:
                print("  - " + v)
            return 2
        print("clean: publication boundary intact")
        return 0

    if not args.dest:
        print("error: --dest required (or use --verify)", file=sys.stderr)
        return 1
    vendor_src = (args.vendor_src or DEFAULT_VENDOR)
    if not vendor_src.is_absolute():
        vendor_src = ROOT / vendor_src
    vendor_src = vendor_src.resolve()
    if not (vendor_src / "dot" / "src").is_dir():
        print("error: vendor source not found: " + str(vendor_src) +
              "\n       pass --vendor-src pointing at a DOT/FLUXREFINE snapshot", file=sys.stderr)
        return 1

    dest = args.dest.resolve()
    DEST = dest
    print("staging export -> " + str(dest))
    stats = stage(dest, vendor_src)
    print("staged %d files, %.1f MiB" % (stats["files"], stats["bytes"] / 1048576))
    if stats["rewritten"]:
        print("machine-path rewrites applied to %d files:" % len(stats["rewritten"]))
        for rel in stats["rewritten"]:
            print("  ~ " + rel)

    violations, files = check_stage(dest)
    if violations:
        print("\nSTAGE REFUSED - violations found:")
        for v in violations:
            print("  - " + v)
        return 2
    print("publication boundary checks: clean")
    print("manifest: " + str(dest / ".stage-manifest.json"))
    return 0


DEST = None

if __name__ == "__main__":
    sys.exit(main())
