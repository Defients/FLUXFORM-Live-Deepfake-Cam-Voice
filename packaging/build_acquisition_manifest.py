"""Build the installer acquisition manifest for a FLUXFORM release.

The acquisition manifest is the small security-sensitive document consumed by
FLUXFORM.Acquisition.exe.  It binds component names, byte counts, SHA-256 pins
and mirror locations together so the bootstrap installer can remain small while
the multi-GiB payload is acquired and verified at install time.
"""
import argparse
import base64
import hashlib
import json
import re
import sys
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import quote, urlparse, urlunsplit

SCHEMA_VERSION = 1
KIND = "fluxform-acquisition-manifest"
HEX64 = re.compile(r"^[0-9a-f]{64}$")
SAFE_NAME = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._ -]*$")


def utcnow():
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def sha256(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def fail(message):
    raise ValueError(message)


def validate_file_name(name, field):
    if not isinstance(name, str) or not name or not SAFE_NAME.match(name):
        fail(field + " is not a safe release file name: " + repr(name))
    if name in (".", "..") or "/" in name or "\\" in name or ":" in name:
        fail(field + " must be a plain relative file name: " + repr(name))
    return name


def validate_hash(value, field):
    if not isinstance(value, str):
        fail(field + " must be a SHA-256 hex string")
    value = value.lower()
    if not HEX64.match(value):
        fail(field + " must be a SHA-256 hex string")
    return value


def validate_base_url(url):
    if not isinstance(url, str) or not url:
        fail("mirror base URL must be a non-empty string")
    parsed = urlparse(url)
    host = (parsed.hostname or "").lower()
    secure = parsed.scheme == "https" or parsed.scheme == "file"
    loopback = parsed.scheme == "http" and (
        host == "localhost" or host == "127.0.0.1" or host == "::1" or host.endswith(".localhost")
    )
    if not (secure or loopback):
        fail("mirror base URL must be HTTPS (or loopback HTTP for tests): " + url)
    if parsed.scheme not in ("https", "http", "file"):
        fail("unsupported mirror URL scheme: " + url)
    return url if url.endswith("/") else url + "/"



def bencode(value):
    if isinstance(value, bytes):
        return str(len(value)).encode("ascii") + b":" + value
    if isinstance(value, str):
        return bencode(value.encode("utf-8"))
    if isinstance(value, int):
        return b"i" + str(value).encode("ascii") + b"e"
    if isinstance(value, (list, tuple)):
        return b"l" + b"".join(bencode(item) for item in value) + b"e"
    if isinstance(value, dict):
        encoded = []
        rows = []
        for key, item in value.items():
            key_bytes = key if isinstance(key, bytes) else str(key).encode("utf-8")
            rows.append((key_bytes, item))
        for key, item in sorted(rows, key=lambda row: row[0]):
            encoded.append(bencode(key))
            encoded.append(bencode(item))
        return b"d" + b"".join(encoded) + b"e"
    raise TypeError("unsupported bencode type " + type(value).__name__)


def common_torrent_webseed_layout(mirrors):
    leaves = []
    parents = []
    for mirror in mirrors:
        parsed = urlparse(mirror["base_url"])
        pieces = [piece for piece in parsed.path.split("/") if piece]
        if not pieces:
            fail("BitTorrent web seeds require a mirror base URL with a final release directory: " + mirror["base_url"])
        leaf = pieces[-1]
        if not SAFE_NAME.match(leaf):
            fail("mirror release directory is not a safe torrent name: " + leaf)
        parent_path = "/" + "/".join(pieces[:-1]) + "/" if len(pieces) > 1 else "/"
        parent = urlunsplit((parsed.scheme, parsed.netloc, parent_path, "", ""))
        leaves.append(leaf)
        parents.append(parent)
    if len(set(leaves)) != 1:
        fail("all BitTorrent mirrors must use the same final release directory name")
    return leaves[0], parents


def torrent_piece_hashes(paths, piece_length):
    pieces = []
    current = bytearray()
    for path in paths:
        with open(str(path), "rb") as handle:
            while True:
                wanted = piece_length - len(current)
                block = handle.read(max(1, min(1024 * 1024, wanted)))
                if not block:
                    break
                offset = 0
                while offset < len(block):
                    wanted = piece_length - len(current)
                    take = min(wanted, len(block) - offset)
                    current.extend(block[offset:offset + take])
                    offset += take
                    if len(current) == piece_length:
                        pieces.append(hashlib.sha1(bytes(current)).digest())
                        current = bytearray()
    if current:
        pieces.append(hashlib.sha1(bytes(current)).digest())
    return b"".join(pieces)


def build_component_torrent(component_id, source, torrent_name, webseeds, piece_length):
    base, archive, rows = source
    if piece_length < 32768 or piece_length > 8 * 1024 * 1024 or piece_length % 16384:
        fail("torrent piece length must be a multiple of 16 KiB from 32 KiB through 8 MiB")
    paths = []
    files = []
    for row in rows:
        path = Path(base) / row["name"]
        if not path.is_file():
            fail("torrent payload part missing: " + str(path))
        paths.append(path)
        files.append({"length": int(row["bytes"]), "path": [row["name"]]})
    info = {
        "files": files,
        "name": torrent_name,
        "piece length": int(piece_length),
        "pieces": torrent_piece_hashes(paths, piece_length),
    }
    info_bytes = bencode(info)
    component_webseeds = list(webseeds)
    if len(files) == 1:
        # MonoTorrent expands directory-style web seeds as <seed>/<torrent-name>/<file>
        # only for multi-file torrents.  A single-file torrent therefore needs the
        # exact file URL; otherwise it repeatedly requests the directory itself.
        filename = quote(files[0]["path"][0])
        component_webseeds = [seed + quote(torrent_name) + "/" + filename for seed in webseeds]
    root = {
        "created by": "FLUXFORM acquisition manifest builder",
        "info": info,
        "url-list": component_webseeds,
    }
    torrent = bencode(root)
    info_hash = hashlib.sha1(info_bytes).hexdigest()
    return {
        "info_hash": info_hash,
        "magnet": "magnet:?xt=urn:btih:" + info_hash + "&dn=" + quote(torrent_name),
        "torrent_sha256": hashlib.sha256(torrent).hexdigest(),
        "torrent_bytes": len(torrent),
        "torrent_base64": base64.b64encode(torrent).decode("ascii"),
    }

def zip_facts(path, component_id):
    path = Path(path)
    if not path.is_file():
        fail("component archive missing for compression/layout inspection: " + str(path))
    file_count = 0
    uncompressed = 0
    has_executable = False
    has_voice_payload = False
    has_vcam_payload = False
    with zipfile.ZipFile(str(path), "r") as archive:
        for info in archive.infolist():
            name = info.filename.replace("\\", "/")
            if info.is_dir():
                continue
            file_count += 1
            uncompressed += info.file_size
            if name == "FLUXFORM/FLUXFORM.exe":
                has_executable = True
            if name.startswith("FLUXFORM/voxtrix/"):
                has_voice_payload = True
            if name.startswith("FLUXFORM/vcam/"):
                has_vcam_payload = True
    if component_id == "core" and not has_executable:
        fail("core archive does not contain FLUXFORM/FLUXFORM.exe")
    if component_id == "voice" and not has_voice_payload:
        fail("voice archive does not contain FLUXFORM/voxtrix/ payload entries")
    if component_id == "vcam" and not has_vcam_payload:
        fail("vcam archive does not contain FLUXFORM/vcam/ payload entries")
    return {"file_count": file_count, "uncompressed_bytes": uncompressed}


def load_parts_manifest(path):
    path = Path(path).resolve()
    if not path.is_file():
        fail("parts manifest missing: " + str(path))
    data = json.loads(path.read_text(encoding="utf-8"))
    if data.get("schema_version") != 1 or data.get("kind") != "fluxform-split-release-asset":
        fail("not a schema-v1 fluxform split-release manifest: " + str(path))
    archive_row = data.get("archive") or {}
    archive_name = validate_file_name(archive_row.get("name"), "archive.name")
    archive_bytes = int(archive_row.get("bytes") or 0)
    archive_sha = validate_hash(archive_row.get("sha256"), "archive.sha256")
    rows = []
    total = 0
    for index, row in enumerate(data.get("parts") or [], 1):
        name = validate_file_name(row.get("name"), "parts[%d].name" % index)
        size = int(row.get("bytes") or 0)
        digest = validate_hash(row.get("sha256"), "parts[%d].sha256" % index)
        if size <= 0:
            fail("parts[%d].bytes must be positive" % index)
        rows.append({"name": name, "bytes": size, "sha256": digest})
        total += size
    if not rows:
        fail("parts manifest contains no parts: " + str(path))
    if archive_bytes != total:
        fail("parts byte total %d does not match archive byte count %d in %s" % (total, archive_bytes, path))
    return path.parent, {"name": archive_name, "bytes": archive_bytes, "sha256": archive_sha}, rows


def synthesize_direct_parts(path):
    path = Path(path).resolve()
    if not path.is_file():
        fail("direct archive missing: " + str(path))
    size = path.stat().st_size
    digest = sha256(path)
    archive = {"name": validate_file_name(path.name, "archive.name"), "bytes": size, "sha256": digest}
    rows = [dict(archive)]
    return path.parent, archive, rows


def verify_component_files(base, archive, rows, component_id):
    for row in rows:
        path = Path(base) / row["name"]
        if not path.is_file():
            fail(component_id + " part missing beside manifest: " + str(path))
        actual_size = path.stat().st_size
        if actual_size != row["bytes"]:
            fail(component_id + " part size mismatch for %s: manifest %d, actual %d" %
                 (row["name"], row["bytes"], actual_size))
        actual_sha = sha256(path)
        if actual_sha != row["sha256"]:
            fail(component_id + " part SHA-256 mismatch for " + row["name"])
    archive_path = Path(base) / archive["name"]
    if archive_path.is_file():
        if archive_path.stat().st_size != archive["bytes"]:
            fail(component_id + " archive size mismatch for " + archive["name"])
        if sha256(archive_path) != archive["sha256"]:
            fail(component_id + " archive SHA-256 mismatch for " + archive["name"])
    elif len(rows) == 1 and rows[0]["name"] == archive["name"]:
        # A direct archive is already the single row checked above.
        pass


def component(component_id, label, required, default_selected, source, skip_content_verify):
    base, archive, rows = source
    if not skip_content_verify:
        verify_component_files(base, archive, rows, component_id)
    archive_path = Path(base) / archive["name"]
    facts = zip_facts(archive_path, component_id)
    return {
        "id": component_id,
        "label": label,
        "required": bool(required),
        "default_selected": bool(default_selected),
        "archive": {
            "name": archive["name"],
            "bytes": archive["bytes"],
            "sha256": archive["sha256"],
            "uncompressed_bytes": facts["uncompressed_bytes"],
            "file_count": facts["file_count"],
        },
        "parts": rows,
    }


def candidate_sources(candidate, explicit_core, explicit_voice, explicit_vcam=None):
    candidate = Path(candidate).resolve() if candidate else None
    core = explicit_core
    voice = explicit_voice
    vcam = explicit_vcam
    if candidate and core is None:
        split = candidate / "FLUXFORM-Portable-Win64.zip.parts.json"
        direct = candidate / "FLUXFORM-Portable-Win64.zip"
        core = split if split.is_file() else direct
    if candidate and voice is None:
        split = candidate / "FLUXFORM-VOXTRIX-Addon-Win64.zip.parts.json"
        direct = candidate / "FLUXFORM-VOXTRIX-Addon-Win64.zip"
        if split.is_file() or direct.is_file():
            voice = split if split.is_file() else direct
    if candidate and vcam is None:
        split = candidate / "FLUXFORM-VCam-Addon-Win64.zip.parts.json"
        direct = candidate / "FLUXFORM-VCam-Addon-Win64.zip"
        if split.is_file() or direct.is_file():
            vcam = split if split.is_file() else direct
    return core, voice, vcam


def source_from_path(path):
    path = Path(path).resolve()
    if path.name.endswith(".parts.json"):
        return load_parts_manifest(path)
    return synthesize_direct_parts(path)


def build(args):
    mirrors = []
    seen_mirror_ids = set()
    for index, url in enumerate(args.base_url, 1):
        base = validate_base_url(url)
        mirror_id = "mirror" + str(index) if len(args.base_url) > 1 else "primary"
        suffix = 1
        original = mirror_id
        while mirror_id in seen_mirror_ids:
            suffix += 1
            mirror_id = original + "-" + str(suffix)
        seen_mirror_ids.add(mirror_id)
        mirrors.append({"id": mirror_id, "kind": urlparse(base).scheme, "base_url": base})
    if not mirrors:
        fail("at least one --base-url is required")

    core_path, voice_path, vcam_path = candidate_sources(args.candidate, args.core, args.voice, args.vcam)
    if core_path is None:
        fail("no core archive or parts manifest supplied")
    core_source = source_from_path(core_path)
    component_sources = {"core": core_source}
    components = [
        component("core", "FLUXFORM core", True, True, core_source, args.skip_content_verify)
    ]
    if voice_path is not None:
        voice_source = source_from_path(voice_path)
        component_sources["voice"] = voice_source
        components.append(component(
            "voice", "VOXTRIX voice conversion", False, args.voice_default,
            voice_source, args.skip_content_verify))
    if vcam_path is not None:
        vcam_source = source_from_path(vcam_path)
        component_sources["vcam"] = vcam_source
        # The camera add-on is default-selected by owner decision: it is a
        # ~300 KiB inert payload (nothing registers without the explicit
        # elevated install step), so opt-out rather than opt-in is the honest
        # default for a feature most camera users want.
        components.append(component(
            "vcam", "FLUXFORM Camera virtual camera", False, True,
            vcam_source, args.skip_content_verify))

    names = set()
    for row in components:
        for part in row["parts"]:
            key = part["name"].lower()
            if key in names:
                fail("two components use the same flat cache file name: " + part["name"])
            names.add(key)

    manifest = {
        "schema_version": SCHEMA_VERSION,
        "kind": KIND,
        "created_utc": utcnow(),
        "product": {
            "name": "FLUXFORM",
            "version": args.version,
            "build_id": args.build_id or (Path(args.candidate).name if args.candidate else ""),
            "distribution_class": args.distribution_class,
        },
        "install": {
            "archive_root": "FLUXFORM/",
            "executable": "FLUXFORM.exe",
            "layout": "machine-portable-v1",
            "preserve_user_state": [
                "settings/", "identities/", "faces/", "recordings/", "diagnostics/",
                "profiles/*.json", "voxtrix/worker/rvc_core/assets/rmvpe/", "voxtrix.backup-*",
            ],
        },
        "mirrors": mirrors,
        "components": components,
        "transports": {
            "http": {"enabled": True},
            "bittorrent": {
                "enabled": False,
                "status": "schema-reserved",
                "note": "Reserved for a future reviewed BitTorrent transport; this manifest is HTTP-only.",
            },
        },
    }
    # Publish peer metadata for the serviced release. Transport and seeding
    # consent remain independent settings, both disabled on new installations.
    if args.enable_bittorrent or (args.version == "2.0.1" and not getattr(args,"http_only",False)):
        torrent_name, webseeds = common_torrent_webseed_layout(mirrors)
        torrent_components = {}
        for row in components:
            torrent_components[row["id"]] = build_component_torrent(
                row["id"], component_sources[row["id"]], torrent_name, webseeds, args.torrent_piece_length)
        manifest["transports"]["bittorrent"] = {
            "enabled": True,
            "status": "active",
            "protocol": "bittorrent-v1-dht-pex-webseed",
            "piece_length": int(args.torrent_piece_length),
            "components": torrent_components,
        }
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--candidate", type=Path, default=None,
                        help="candidate directory containing the canonical release archives/parts")
    parser.add_argument("--core", type=Path, default=None,
                        help="core archive or .parts.json; defaults to the canonical candidate names")
    parser.add_argument("--vcam", type=Path, default=None,
                        help="optional vcam add-on archive or .parts.json manifest")
    parser.add_argument("--voice", type=Path, default=None,
                        help="voice archive or .parts.json; omit for a core-only manifest")
    parser.add_argument("--base-url", action="append", required=True,
                        help="HTTPS mirror base URL ending at the release asset directory; repeat for mirrors")
    parser.add_argument("--version", required=True, help="product version, for example 1.1.0")
    parser.add_argument("--build-id", default=None)
    parser.add_argument("--distribution-class", default="PUBLIC_CORE_CANDIDATE")
    parser.add_argument("--voice-default", action="store_true",
                        help="select the optional voice component by default in interactive installs")
    parser.add_argument("--skip-content-verify", action="store_true",
                        help="trust input part hashes without re-hashing local payload files")
    transport = parser.add_mutually_exclusive_group()
    transport.add_argument("--http-only", action="store_true", help="omit peer metadata for an explicitly HTTP-only build")
    transport.add_argument("--enable-bittorrent", action="store_true",
                        help="embed deterministic trackerless per-component BitTorrent v1 metadata")
    parser.add_argument("--torrent-piece-length", type=int, default=4 * 1024 * 1024,
                        help="BitTorrent piece length in bytes; tests may reduce it")
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    try:
        manifest = build(args)
    except (ValueError, OSError, zipfile.BadZipFile, json.JSONDecodeError) as error:
        print("error: " + str(error), file=sys.stderr)
        return 2
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
    print(json.dumps({
        "output": str(args.output),
        "components": len(manifest["components"]),
        "mirrors": len(manifest["mirrors"]),
        "download_bytes": sum(part["bytes"] for row in manifest["components"] for part in row["parts"]),
    }, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
