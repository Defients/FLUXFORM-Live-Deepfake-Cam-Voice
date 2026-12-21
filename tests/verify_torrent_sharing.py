#!/usr/bin/env python3
"""Deterministic BitTorrent acquisition/seeding validation.

Uses tiny loopback fixtures to validate torrent metadata, web-seed acquisition,
manual-peer transfer, lifecycle cleanup, consent-aware cache retention, and
uninstall removal. No external network or user data is used.
"""
import argparse
import base64
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import threading
import time
from http.server import ThreadingHTTPServer

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("verify_acquisition", ROOT / "tests" / "verify_acquisition.py")
va = importlib.util.module_from_spec(spec)
spec.loader.exec_module(va)


def bdecode(data, pos=0):
    token = data[pos:pos + 1]
    if token == b"i":
        end = data.index(b"e", pos)
        return int(data[pos + 1:end]), end + 1
    if token == b"l":
        pos += 1
        rows = []
        while data[pos:pos + 1] != b"e":
            value, pos = bdecode(data, pos)
            rows.append(value)
        return rows, pos + 1
    if token == b"d":
        pos += 1
        row = {}
        while data[pos:pos + 1] != b"e":
            key, pos = bdecode(data, pos)
            value, pos = bdecode(data, pos)
            row[key] = value
        return row, pos + 1
    if token.isdigit():
        colon = data.index(b":", pos)
        size = int(data[pos:colon])
        start = colon + 1
        return data[start:start + size], start + size
    raise ValueError("invalid bencode at %d" % pos)


def read_json(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def wait_for(predicate, timeout=15, label="condition"):
    end = time.time() + timeout
    while time.time() < end:
        if predicate():
            return
        time.sleep(0.15)
    raise AssertionError("timed out waiting for " + label)


def build_torrent_manifest(work, payload, port):
    release = payload / "release"
    if release.exists():
        shutil.rmtree(str(release))
    release.mkdir()
    for path in payload.iterdir():
        if path.is_file() and (".part" in path.name or path.name.endswith(".parts.json") or path.name.endswith(".zip")):
            shutil.copy2(str(path), str(release / path.name))
    output = payload / "manifest-torrent.json"
    cmd = [
        sys.executable, "-B", str(ROOT / "packaging" / "build_acquisition_manifest.py"),
        "--core", str(release / "FLUXFORM-Portable-Win64.zip.parts.json"),
        "--voice", str(release / "FLUXFORM-VOXTRIX-Addon-Win64.zip.parts.json"),
        "--version", "1.0.1", "--build-id", "torrent-test",
        "--base-url", "http://127.0.0.1:%d/release/" % port,
        "--enable-bittorrent", "--torrent-piece-length", "32768",
        "--output", str(output),
    ]
    result = va.run_command(cmd)
    if result.returncode:
        raise AssertionError("torrent manifest generation failed:\n" + result.stdout)
    return output


def validate_torrent_metadata(manifest_path, rebuilt_path):
    data = read_json(manifest_path)
    bt = data["transports"]["bittorrent"]
    if not bt.get("enabled") or bt.get("status") != "active":
        raise AssertionError("BitTorrent transport is not active")
    expected_components = {row["id"]: row for row in data["components"]}
    if set(bt["components"]) != set(expected_components):
        raise AssertionError("torrent component set mismatch")
    for component_id, row in bt["components"].items():
        blob = base64.b64decode(row["torrent_base64"])
        if hashlib.sha256(blob).hexdigest() != row["torrent_sha256"]:
            raise AssertionError("embedded torrent sha256 mismatch")
        decoded, end = bdecode(blob)
        if end != len(blob):
            raise AssertionError("trailing bytes in torrent metadata")
        if b"announce" in decoded or b"announce-list" in decoded or b"creation date" in decoded:
            raise AssertionError("tracker or nondeterministic timestamp present")
        name = decoded[b"info"][b"name"]
        if name != data["mirrors"][0]["base_url"].rstrip("/").split("/")[-1].encode():
            raise AssertionError("torrent name is not the common release leaf")
        files = decoded[b"info"][b"files"]
        expected = [(part["name"].encode(), part["bytes"]) for part in expected_components[component_id]["parts"]]
        actual = [(f[b"path"][0], f[b"length"]) for f in files]
        if actual != expected:
            raise AssertionError("torrent file list does not exactly match manifest parts for " + component_id)
        for f in files:
            path = f[b"path"][0]
            if b"/" in path or b"\\" in path or path in (b".", b".."):
                raise AssertionError("unsafe torrent path")
        urls = decoded.get(b"url-list")
        mirror_bases = [mirror["base_url"].encode() for mirror in data["mirrors"]]
        expected_urls = [base + expected[0][0] if len(expected)==1 else base[:-len(name)-1] for base in mirror_bases]
        if not urls or sorted(urls) != sorted(expected_urls):
            raise AssertionError("web seeds are not parent release URLs")
        piece_length = int(bt["piece_length"])
        if decoded[b"info"][b"piece length"] != piece_length:
            raise AssertionError("torrent piece length mismatch")
        piece_count = (sum(length for _, length in expected) + piece_length - 1) // piece_length
        if len(decoded[b"info"][b"pieces"]) != piece_count * 20:
            raise AssertionError("torrent piece hash count mismatch")
    # Rebuilding the unchanged input must produce byte-identical embedded torrents.
    if rebuilt_path.exists():
        first = read_json(manifest_path)["transports"]["bittorrent"]["components"]
        second = read_json(rebuilt_path)["transports"]["bittorrent"]["components"]
        for component_id in first:
            if first[component_id]["torrent_base64"] != second[component_id]["torrent_base64"]:
                raise AssertionError("torrent metadata generation is not deterministic")


def acquisition_install(exe, manifest_url, install, extra):
    result_json = install.parent / (install.name + "-result.json")
    cmd = va.acquisition_args(exe, manifest_url, install, result_json) + extra
    return va.run_command(cmd)


def user_state(install):
    key = hashlib.sha256(str(install.resolve()).upper().encode()).hexdigest()[:24].upper()
    return Path(os.environ["LOCALAPPDATA"]) / "FLUXFORM" / "Sharing" / key


def write_settings(install, enabled=True, continue_after_exit=False, logon=False, rate=0):
    settings = user_state(install)
    settings.mkdir(parents=True, exist_ok=True)
    (settings / "torrent-sharing.json").write_text(json.dumps({
        "schema_version": 1, "kind": "fluxform-torrent-sharing-settings",
        "enabled": enabled, "continue_after_exit": continue_after_exit,
        "start_at_logon": logon, "upload_limit_kibps": rate,
        "consent_version": "sharing-v1", "updated_utc": "test"
    }), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--acquisition", type=Path, default=ROOT / "dist" / "installer" / "FLUXFORM.Acquisition.Console.exe")
    parser.add_argument("--seeder", type=Path, default=ROOT / "dist" / "installer" / "sharing-runtime" / "FLUXFORM.Seeder.exe")
    parser.add_argument("--work", type=Path, default=ROOT / "tests" / "generated" / "torrent-sharing-verify")
    parser.add_argument("--json", type=Path, default=None)
    args = parser.parse_args()
    if not args.acquisition.is_file() or not args.seeder.is_file():
        print("error: build acquisition and torrent runtime first", file=sys.stderr)
        return 2
    work = args.work.resolve()
    if work.exists():
        shutil.rmtree(str(work))
    work.mkdir(parents=True)
    # The seeder keys its machine-local state (including stop.requests) by install
    # path under LOCALAPPDATA; a prior run's residue must not leak into this run.
    for fixture_install in (work / "install-sharing", work / "install-default-off", work / "seed-install"):
        stale = user_state(fixture_install)
        if stale.exists():
            shutil.rmtree(str(stale))
    payload, _, _ = va.make_fixture(work)
    server = ThreadingHTTPServer(("127.0.0.1", 0), va.RangeFixtureHandler)
    server.fixture_dir = payload
    server.range_requests = []
    server.truncate_name = ""
    server.truncate_bytes = 0
    server.truncate_used = True
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    port = server.server_address[1]
    report = {"checks": [], "status": "passed"}
    children = []

    def check(name):
        report["checks"].append({"name": name, "status": "passed"})
        print("ok - " + name)

    try:
        manifest = build_torrent_manifest(work, payload, port)
        rebuilt = payload / "manifest-torrent-rebuilt.json"
        cmd = [
            sys.executable, "-B", str(ROOT / "packaging" / "build_acquisition_manifest.py"),
            "--core", str(payload / "release" / "FLUXFORM-Portable-Win64.zip.parts.json"),
            "--voice", str(payload / "release" / "FLUXFORM-VOXTRIX-Addon-Win64.zip.parts.json"),
            "--version", "1.0.1", "--build-id", "torrent-test",
            "--base-url", "http://127.0.0.1:%d/release/" % port,
            "--enable-bittorrent", "--torrent-piece-length", "32768", "--output", str(rebuilt),
        ]
        if va.run_command(cmd).returncode:
            raise AssertionError("manifest rebuild failed")
        validate_torrent_metadata(manifest, rebuilt)
        check("deterministic trackerless per-component torrent metadata matches exact payload allowlist")

        url = "http://127.0.0.1:%d/release/manifest-torrent.json" % port
        # The fixture server maps /release/manifest-torrent.json to payload/release; copy it there.
        shutil.copy2(str(manifest), str(payload / "release" / "manifest-torrent.json"))
        install = work / "install-sharing"
        result = acquisition_install(args.acquisition, url, install, [
            "--include-voice", "--torrent-transport", "on", "--sharing", "on",
            "--sharing-background", "off", "--sharing-logon", "off", "--sharing-upload-kbps", "0"])
        if result.returncode:
            raise AssertionError("torrent opt-in install failed:\n" + result.stdout)
        settings = read_json(install / "app" / "settings" / "torrent-sharing.json")
        if not settings.get("enabled"):
            raise AssertionError("sharing consent was not persisted")
        if not (install / "download-cache").is_dir() or not list((install / "download-cache").glob("*.part*")):
            raise AssertionError("verified cache was not retained for an opted-in install")
        if not (install / "sharing-runtime" / "FLUXFORM.Seeder.exe").is_file():
            raise AssertionError("sharing runtime was not installed")
        if not (install / "acquisition-manifest.json").is_file():
            raise AssertionError("validated acquisition manifest was not persisted")
        log = (install / "install.log").read_text(encoding="utf-8", errors="ignore")
        if "Hybrid BitTorrent/web-seed acquisition completed" not in log:
            raise AssertionError("torrent transport was not used:\n" + log[-4000:])
        check("opt-in hybrid torrent/web-seed install verifies, extracts, installs runtime, and retains cache")

        offinstall = work / "install-default-off"
        result = acquisition_install(args.acquisition, url, offinstall, [])
        if result.returncode:
            raise AssertionError("default install failed:\n" + result.stdout)
        offsettings = read_json(offinstall / "app" / "settings" / "torrent-sharing.json")
        if offsettings.get("enabled") or (offinstall / "download-cache").exists():
            raise AssertionError("silent/default install opted in or retained sharing cache")
        check("unspecified quiet install defaults off and cleans cache")

        # Direct peer proof: a complete seeder serves an empty client whose web seeds are disabled.
        seed_install = work / "seed-install"
        seed_cache = seed_install / "download-cache"
        seed_state = user_state(seed_install)
        seed_cache.mkdir(parents=True)
        shutil.copyfile(install / "acquisition-manifest.json", seed_install / "acquisition-manifest.json")
        for part in (install / "download-cache").glob("*.part*"):
            shutil.copy2(str(part), str(seed_cache / part.name))
        write_settings(seed_install, True, True, False, 0)
        seed_cmd = [str(args.seeder), "--mode", "seed", "--manifest", str(seed_install / "acquisition-manifest.json"),
                    "--cache", str(seed_cache), "--state", str(seed_state), "--install-root", str(seed_install)]
        seed = subprocess.Popen(seed_cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, cwd=str(args.seeder.parent))
        children.append(seed)
        wait_for(lambda: (seed_state / "status.json").exists(), 15, "seeder status")
        def seeding():
            try:
                return read_json(seed_state / "status.json").get("state") == "seeding"
            except Exception:
                return False
        wait_for(seeding, 20, "seeder completion")
        listen_port = int(read_json(seed_state / "status.json")["listen_port"])
        client_cache = work / "client-cache"
        client_state = work / "client-state"
        client_cache.mkdir(); client_state.mkdir()
        result = subprocess.run([str(args.seeder), "--mode", "acquire", "--manifest", str(install / "acquisition-manifest.json"),
                                 "--cache", str(client_cache), "--state", str(client_state), "--components", "core,voice",
                                 "--disable-webseeds", "--peer", "127.0.0.1:%d" % listen_port], cwd=str(ROOT), stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=60)
        if result.returncode:
            raise AssertionError("manual-peer torrent acquisition failed:\n" + result.stdout[-3000:])
        data = read_json(install / "acquisition-manifest.json")
        for component in data["components"]:
            for part in component["parts"]:
                target = client_cache / part["name"]
                if not target.is_file() or hashlib.sha256(target.read_bytes()).hexdigest() != part["sha256"]:
                    raise AssertionError("peer-transferred part missing or SHA-256 mismatch: " + part["name"])
        (seed_state / "stop.request").write_text("stop", encoding="ascii")
        wait_for(lambda: seed.poll() is not None, 10, "seed helper stop")
        check("manual loopback peer transfer completes all payload parts with web seeds disabled and stop request works")

        result = va.run_command([str(args.acquisition), "--quiet", "--uninstall", "--install-root", str(install),
                                 "--result-json", str(work / "uninstall-result.json")])
        if result.returncode:
            raise AssertionError("uninstall failed:\n" + result.stdout)
        for relative in ("download-cache", "torrent-state", "sharing-runtime", "acquisition-manifest.json"):
            if (install / relative).exists():
                raise AssertionError("uninstall left sharing artifact: " + relative)
        check("uninstall removes sharing cache, torrent state, runtime, and persisted manifest")
    except Exception as error:
        report["status"] = "failed"
        report["error"] = str(error)
        print("error: " + str(error), file=sys.stderr)
    finally:
        for child in children:
            if child.poll() is None:
                try:
                    child.kill()
                except Exception:
                    pass
        server.shutdown(); server.server_close(); thread.join(5)

    output = args.json or (work / "verify-torrent-sharing.json")
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=1) + "\n", encoding="utf-8")
    return 1 if report["status"] != "passed" else 0


if __name__ == "__main__":
    raise SystemExit(main())
