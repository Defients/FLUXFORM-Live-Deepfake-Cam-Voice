"""Deterministic validation for the FLUXFORM acquisition engine.

Creates small synthetic core/voice release archives, serves them through a
loopback range-capable HTTP server, and validates install, resumable download,
optional-component selection, upgrade preservation, selective uninstall, and
archive traversal rejection without contacting the network or touching a real
installation.
"""
import argparse
import functools
import hashlib
import json
import os
import shutil
import subprocess
import sys
import threading
import time
import urllib.parse
import zipfile
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PACKAGING = ROOT / "packaging"
sys.path.insert(0, str(PACKAGING))


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def deterministic_bytes(seed, size):
    result = bytearray()
    counter = 0
    while len(result) < size:
        result.extend(hashlib.sha256((seed + str(counter)).encode("ascii")).digest())
        counter += 1
    return bytes(result[:size])


def write_zip(path, entries):
    with zipfile.ZipFile(str(path), "w", zipfile.ZIP_DEFLATED) as archive:
        for name, data in entries:
            archive.writestr(name, data)


def run_command(command, cwd=ROOT):
    return subprocess.run(command, cwd=str(cwd), stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)


def read_json_no_bom(path):
    data = Path(path).read_bytes()
    if data.startswith(b"\xef\xbb\xbf"):
        raise AssertionError("JSON output unexpectedly has a UTF-8 BOM: " + str(path))
    return json.loads(data.decode("utf-8"))


class RangeFixtureHandler(SimpleHTTPRequestHandler):
    def log_message(self, fmt, *args):
        return

    def fixture_path(self):
        parsed = urllib.parse.urlsplit(self.path)
        rel = urllib.parse.unquote(parsed.path).lstrip("/").replace("\\", "/")
        pieces = [piece for piece in rel.split("/") if piece not in ("", ".")]
        if any(piece == ".." for piece in pieces):
            return None
        return Path(self.server.fixture_dir).joinpath(*pieces)

    def do_GET(self):
        path = self.fixture_path()
        if path is None or not path.is_file():
            self.send_error(404)
            return
        size = path.stat().st_size
        start = 0
        end = size - 1
        partial = False
        range_header = self.headers.get("Range")
        if range_header and range_header.startswith("bytes="):
            try:
                spec = range_header[6:].split(",", 1)[0].strip()
                left, right = spec.split("-", 1)
                if left:
                    start = int(left)
                if right:
                    end = min(size - 1, int(right))
                if start < 0 or start >= size or end < start:
                    self.send_error(416)
                    return
                partial = True
                self.server.range_requests.append((path.name, range_header))
            except ValueError:
                self.send_error(400)
                return

        truncate = 0
        if path.name == self.server.truncate_name and not self.server.truncate_used:
            truncate = min(self.server.truncate_bytes, max(1, size // 2))
            self.server.truncate_used = True

        status = 206 if partial else 200
        length = end - start + 1
        if truncate:
            length = min(length, truncate)
            status = 200
        self.send_response(status)
        self.send_header("Content-Type", "application/octet-stream")
        self.send_header("Content-Length", str(length))
        if partial and not truncate:
            self.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, size))
        self.end_headers()
        with open(str(path), "rb") as handle:
            handle.seek(start)
            remaining = length
            while remaining:
                block = handle.read(min(65536, remaining))
                if not block:
                    break
                try:
                    self.wfile.write(block)
                except (BrokenPipeError, ConnectionResetError):
                    return
                remaining -= len(block)

    def do_HEAD(self):
        path = self.fixture_path()
        if path is None or not path.is_file():
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Length", str(path.stat().st_size))
        self.end_headers()


def make_fixture(work):
    payload = work / "payload"
    payload.mkdir(parents=True)
    core = payload / "FLUXFORM-Portable-Win64.zip"
    voice = payload / "FLUXFORM-VOXTRIX-Addon-Win64.zip"
    write_zip(core, [
        ("FLUXFORM/FLUXFORM.exe", b"FLUXFORM-TEST-EXECUTABLE"),
        ("FLUXFORM/assets/core.bin", deterministic_bytes("core", 160 * 1024)),
        ("FLUXFORM/profiles/Neutral.json", b'{"neutral":true}\n'),
    ])
    write_zip(voice, [
        ("FLUXFORM/voxtrix/voice.bin", deterministic_bytes("voice", 40 * 1024)),
    ])
    vcam = payload / "FLUXFORM-VCam-Addon-Win64.zip"
    write_zip(vcam, [
        ("FLUXFORM/vcam/native/FluxformVcamSource.dll", deterministic_bytes("vcam-dll", 20 * 1024)),
        ("FLUXFORM/vcam/native/FluxformVcamCtl.exe", deterministic_bytes("vcam-ctl", 8 * 1024)),
        ("FLUXFORM/vcam/Install-Vcam.ps1", b"exit 0" + bytes([10])),
        ("FLUXFORM/vcam/Uninstall-Vcam.ps1", b"exit 0" + bytes([10])),
    ])
    for archive, part_bytes in ((core, 17000), (voice, 9000), (vcam, 7000)):
        result = run_command([
            sys.executable, "-B", str(PACKAGING / "split_release_asset.py"), str(archive),
            "--part-bytes", str(part_bytes),
        ])
        if result.returncode:
            raise AssertionError("split fixture failed:\n" + result.stdout)
    return payload, core, voice


def build_manifest(work, payload, port, corrupt=False, insecure=False):
    output = payload / ("manifest-corrupt.json" if corrupt else ("manifest-insecure.json" if insecure else "manifest.json"))
    base_url = "http://127.0.0.1:%d/" % port
    result = run_command([
        sys.executable, "-B", str(PACKAGING / "build_acquisition_manifest.py"),
        "--candidate", str(payload),
        "--version", "1.0.1",
        "--build-id", "acquisition-test",
        "--base-url", base_url,
        "--output", str(output),
    ])
    if result.returncode:
        raise AssertionError("manifest generation failed:\n" + result.stdout)
    if corrupt:
        data = json.loads(output.read_text(encoding="utf-8"))
        digest = data["components"][0]["parts"][0]["sha256"]
        data["components"][0]["parts"][0]["sha256"] = "0" + digest[1:]
        output.write_text(json.dumps(data), encoding="utf-8")
    if insecure:
        data = json.loads(output.read_text(encoding="utf-8"))
        data["mirrors"][0]["base_url"] = "http://example.invalid/"
        output.write_text(json.dumps(data), encoding="utf-8")
    return output


def make_traversal_fixture(work, port):
    payload = work / "payload-traversal"
    payload.mkdir(parents=True)
    core = payload / "FLUXFORM-Portable-Win64.zip"
    write_zip(core, [
        ("FLUXFORM/FLUXFORM.exe", b"FLUXFORM-TEST-EXECUTABLE"),
        ("FLUXFORM/../evil.txt", b"evil"),
    ])
    result = run_command([
        sys.executable, "-B", str(PACKAGING / "split_release_asset.py"), str(core),
        "--part-bytes", "500",
    ])
    if result.returncode:
        raise AssertionError("split traversal fixture failed:\n" + result.stdout)
    output = payload / "manifest-traversal.json"
    result = run_command([
        sys.executable, "-B", str(PACKAGING / "build_acquisition_manifest.py"),
        "--core", str(payload / "FLUXFORM-Portable-Win64.zip.parts.json"),
        "--version", "1.0.1",
        "--build-id", "acquisition-traversal-test",
        "--base-url", "http://127.0.0.1:%d/" % port,
        "--output", str(output),
    ])
    if result.returncode:
        raise AssertionError("traversal manifest generation failed:\n" + result.stdout)
    return payload, output


def acquisition_args(exe, manifest, install_root, result_json):
    return [
        str(exe), "--quiet",
        "--manifest", str(manifest),
        "--install-root", str(install_root),
        "--result-json", str(result_json),
        "--log", str(install_root / "install.log"),
    ]


def assert_file(path, expected):
    data = Path(path).read_bytes()
    if data != expected:
        raise AssertionError("file content mismatch: %s (sha256 %s)" % (path, sha256_bytes(data)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--acquisition", type=Path, default=ROOT / "dist" / "installer" / "FLUXFORM.Acquisition.Console.exe")
    parser.add_argument("--work", type=Path, default=ROOT / "tests" / "generated" / "acquisition-verify")
    parser.add_argument("--json", type=Path, default=None)
    args = parser.parse_args()
    exe = args.acquisition.resolve()
    if not exe.is_file():
        print("error: acquisition executable missing; run packaging/installer/Build-Acquisition.ps1 first", file=sys.stderr)
        return 2
    work = args.work.resolve()
    if work.exists():
        shutil.rmtree(str(work))
    work.mkdir(parents=True)

    payload, core_zip, voice_zip = make_fixture(work)
    server = ThreadingHTTPServer(("127.0.0.1", 0), RangeFixtureHandler)
    server.fixture_dir = payload
    server.range_requests = []
    server.truncate_name = "FLUXFORM-Portable-Win64.zip.part002"
    server.truncate_bytes = 3000
    server.truncate_used = False
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    port = server.server_address[1]

    report = {"checks": [], "status": "passed"}
    def check(name):
        report["checks"].append({"name": name, "status": "passed"})
        print("ok - " + name)

    try:
        manifest = build_manifest(work, payload, port)
        install = work / "install-full"
        result_json = work / "result-full.json"
        result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest.json" % port, install, result_json) + ["--include-voice", "--progress-json", str(work / "progress-full.json"), "--cancel-file", str(work / "cancel-unused.request")])
        if result.returncode:
            raise AssertionError("full install failed:\n" + result.stdout)
        assert_file(install / "app" / "FLUXFORM.exe", b"FLUXFORM-TEST-EXECUTABLE")
        assert_file(install / "app" / "assets" / "core.bin", deterministic_bytes("core", 160 * 1024))
        assert_file(install / "app" / "voxtrix" / "voice.bin", deterministic_bytes("voice", 40 * 1024))
        assert_file(install / "app" / "vcam" / "native" / "FluxformVcamSource.dll", deterministic_bytes("vcam-dll", 20 * 1024))
        assert_file(install / "app" / "vcam" / "Install-Vcam.ps1", b"exit 0" + bytes([10]))
        install_log = (install / "install.log").read_text(encoding="utf-8", errors="replace")
        if "FLUXFORM Camera driver registered" not in install_log:
            tail = chr(10).join(install_log.splitlines()[-14:])
            raise AssertionError("vcam registration pin failed; log tail:" + chr(10) + tail)
        if not server.range_requests:
            raise AssertionError("resumable download never used an HTTP Range request")
        state = read_json_no_bom(install / "install-state.json")
        if state.get("components") and len(state["components"]) != 3:
            raise AssertionError("install state does not record both components")
        outcome = read_json_no_bom(result_json)
        if not outcome.get("Success"):
            raise AssertionError("result JSON does not report success")
        if (install / "download-cache").exists():
            raise AssertionError("download cache was not cleaned after a successful default install")
        if not (install / "FLUXFORM.Acquisition.exe").exists():
            raise AssertionError("installed update helper was not copied beside the machine installation")
        check("split multipart install, concatenated ZIP extraction, resume, hashes, optional voice")

        install_core = work / "install-core"
        result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest.json" % port, install_core, work / "result-core.json"))
        if result.returncode:
            raise AssertionError("core-only install failed:\n" + result.stdout)
        if (install_core / "app" / "voxtrix").exists():
            raise AssertionError("voice payload was installed despite default optional exclusion")
        check("optional voice component is excluded unless selected")

        app = install / "app"
        (app / "settings").mkdir(exist_ok=True)
        (app / "identities").mkdir(exist_ok=True)
        (app / "profiles" / "Custom.json").write_text("custom-profile", encoding="utf-8")
        (app / "settings" / "user.json").write_text("secret-setting", encoding="utf-8")
        (app / "identities" / "me.json").write_text("identity", encoding="utf-8")
        rmvpe = app / "voxtrix" / "worker" / "rvc_core" / "assets" / "rmvpe"
        rmvpe.mkdir(parents=True, exist_ok=True)
        (rmvpe / "rmvpe.pt").write_bytes(b"user-acquired-weight")
        backup = app / "voxtrix.backup-test"
        backup.mkdir(exist_ok=True)
        (backup / "blob").write_bytes(b"backup")
        result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest.json" % port, install, work / "result-upgrade.json") + ["--include-voice"])
        if result.returncode:
            raise AssertionError("upgrade install failed:\n" + result.stdout)
        for rel, expected in (
            ("settings/user.json", b"secret-setting"),
            ("identities/me.json", b"identity"),
            ("profiles/Custom.json", b"custom-profile"),
            ("voxtrix/worker/rvc_core/assets/rmvpe/rmvpe.pt", b"user-acquired-weight"),
            ("voxtrix.backup-test/blob", b"backup"),
        ):
            assert_file(app / rel.replace("/", os.sep), expected)
        assert_file(app / "profiles" / "Neutral.json", b'{"neutral":true}\n')
        check("upgrade preserves user-controlled state while replacing payload content")

        corrupt_manifest = build_manifest(work, payload, port, corrupt=True)
        corrupt_install = work / "install-corrupt"
        result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest-corrupt.json" % port, corrupt_install, work / "result-corrupt.json"))
        if result.returncode == 0:
            raise AssertionError("corrupt part hash was not rejected")
        if "SHA-256 mismatch" not in result.stdout:
            raise AssertionError("corrupt part failure was not a SHA-256 mismatch:\n" + result.stdout)
        if not (corrupt_install / "download-cache").exists():
            raise AssertionError("download cache was not retained for resume after a failed install")
        check("part tampering fails closed and retains resumable evidence")

        insecure_manifest = build_manifest(work, payload, port, insecure=True)
        result = run_command(acquisition_args(exe, str(insecure_manifest), work / "install-insecure", work / "result-insecure.json"))
        if result.returncode == 0 or "HTTPS" not in result.stdout:
            raise AssertionError("non-loopback plain HTTP mirror was not rejected:\n" + result.stdout)
        check("non-loopback plain HTTP mirrors are rejected")

        traversal_payload, traversal_manifest = make_traversal_fixture(work, port)
        original_fixture = server.fixture_dir
        server.fixture_dir = traversal_payload
        try:
            traversal_install = work / "install-traversal"
            result = run_command(acquisition_args(exe, str(traversal_manifest), traversal_install, work / "result-traversal.json"))
        finally:
            server.fixture_dir = original_fixture
        if result.returncode == 0:
            raise AssertionError("archive traversal entry was not rejected")
        if (work / "evil.txt").exists() or (traversal_install / "evil.txt").exists():
            raise AssertionError("archive traversal wrote outside the extraction root")
        check("zip traversal entries are rejected")

        progress = json.loads((work / "progress-full.json").read_text(encoding="utf-8"))
        if progress.get("Schema") != "fluxform-acquisition-progress-v1" or progress.get("Phase") != "Installation complete" or progress.get("Fraction") != 1:
            raise AssertionError("successful install did not emit a complete progress record: %r" % progress)
        if progress.get("BytesDone") != progress.get("BytesTotal") or not progress.get("BytesTotal"):
            raise AssertionError("successful install emitted inconsistent byte accounting: %r" % progress)
        check("successful acquisition emits truthful machine-readable progress")

        cancel_install = work / "install-cancelled"
        cancel_file = work / "cancel-test.request"
        cancel_file.write_text("cancelled by deterministic validation\n", encoding="utf-8")
        result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest.json" % port, cancel_install, work / "result-cancelled.json") + [
            "--include-voice", "--progress-json", str(work / "progress-cancelled.json"), "--cancel-file", str(cancel_file),
        ])
        if result.returncode != 2:
            raise AssertionError("pre-signalled cancellation did not return the cooperative cancellation exit code: %s\n%s" % (result.returncode, result.stdout))
        cancelled_result = json.loads((work / "result-cancelled.json").read_text(encoding="utf-8"))
        if not cancelled_result.get("Cancelled") or cancelled_result.get("Success"):
            raise AssertionError("cancelled acquisition result JSON is untruthful: %r" % cancelled_result)
        cancelled_progress = json.loads((work / "progress-cancelled.json").read_text(encoding="utf-8"))
        if cancelled_progress.get("Phase") != "Cancelling":
            raise AssertionError("cancelled acquisition did not expose the cancelling phase: %r" % cancelled_progress)
        if not cancel_install.exists():
            raise AssertionError("keep-files cancellation removed the installation root unexpectedly")
        check("pre-signalled cooperative cancellation exits distinctly and reports truthful state")

        delete_install = work / "install-cancel-delete"
        delete_cancel = work / "cancel-delete-test.request"
        delete_cancel.write_text(json.dumps({"schema":"fluxform-cancel-request-v1","operation_id":"live-operation","delete_install_root":True,"install_root":str(delete_install)}), encoding="utf-8")
        result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest.json" % port, delete_install, work / "result-cancel-delete.json") + [
            "--include-voice", "--progress-json", str(work / "progress-cancel-delete.json"), "--cancel-file", str(delete_cancel), "--operation-id", "live-operation",
        ])
        if result.returncode != 2:
            raise AssertionError("delete-all cancellation did not return the cancellation exit code: %r" % result)
        if delete_install.exists():
            raise AssertionError("delete-all cancellation left the installation root behind")
        delete_result = json.loads((work / "result-cancel-delete.json").read_text(encoding="utf-8"))
        if not delete_result.get("Cancelled") or "partial installation deleted" not in str(delete_result.get("Error")):
            raise AssertionError("delete-all cancellation result JSON is untruthful: %r" % delete_result)
        check("delete-all cancellation removes the partial installation root and exits distinctly")

        stale_install = work / "install-stale-cancel"
        stale_cancel = work / "cancel-stale-test.request"
        stale_cancel.write_text(json.dumps({"schema":"fluxform-cancel-request-v1","operation_id":"stale-operation","delete_install_root":True,"install_root":str(stale_install)}), encoding="utf-8")
        result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest.json" % port, stale_install, work / "result-stale-cancel.json") + [
            "--include-voice", "--cancel-file", str(stale_cancel), "--operation-id", "live-operation",
        ])
        if result.returncode != 0:
            raise AssertionError("stale operation cancellation request was not ignored:\n" + result.stdout)
        if not (stale_install / "app" / "FLUXFORM.exe").exists():
            raise AssertionError("stale-operation validation did not complete installation")
        check("stale operation cancellation requests are ignored")

        portable_target = work / "PortableFlux"
        shutil.copytree(str(app), str(portable_target))
        (portable_target / "settings" / "portable-secret.json").write_bytes(b"portable-secret")
        sleeper = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(1.2)"])
        portable_workspace = work / "PortableFlux.update-work"
        try:
            result = run_command(acquisition_args(exe, "http://127.0.0.1:%d/manifest.json" % port, portable_workspace, work / "result-portable-update.json") + [
                "--target-app-root", str(portable_target), "--wait-for-exit-pid", str(sleeper.pid),
                "--skip-registration", "--skip-driver-registration", "--sharing", "off", "--torrent-transport", "off",
                "--voice-policy", "off", "--vcam-policy", "off",
            ])
        finally:
            if sleeper.poll() is None:
                sleeper.kill()
                sleeper.wait(5)
        if result.returncode:
            raise AssertionError("portable in-place update failed:\n" + result.stdout)
        assert_file(portable_target / "settings" / "portable-secret.json", b"portable-secret")
        assert_file(portable_target / "profiles" / "Neutral.json", b'{"neutral":true}\n')
        if (portable_workspace / "install-state.json").exists() or (portable_workspace / "FLUXFORM.Acquisition.exe").exists():
            raise AssertionError("portable update mode wrote machine installation registration state")
        if not (portable_workspace / "install.log").exists():
            raise AssertionError("portable update did not write the requested update log")
        check("portable target-root update waits for owner exit, preserves state, and skips machine registration")

        result = run_command([
            str(exe), "--quiet", "--uninstall", "--install-root", str(install),
            "--result-json", str(work / "result-uninstall.json"),
        ])
        if result.returncode:
            raise AssertionError("selective uninstall failed:\n" + result.stdout)
        if (app / "FLUXFORM.exe").exists() or (app / "assets" / "core.bin").exists():
            raise AssertionError("selective uninstall left payload content behind")
        assert_file(app / "settings" / "user.json", b"secret-setting")
        assert_file(app / "identities" / "me.json", b"identity")
        assert_file(app / "profiles" / "Custom.json", b"custom-profile")
        assert_file(rmvpe / "rmvpe.pt", b"user-acquired-weight")
        check("selective uninstall removes payload while preserving user-controlled state")
    except Exception as error:
        report["status"] = "failed"
        report["error"] = str(error)
        print("error: " + str(error), file=sys.stderr)
    finally:
        server.shutdown()
        server.server_close()
        thread.join(5)

    output = args.json or (work / "verify-acquisition.json")
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=1) + "\n", encoding="utf-8")
    return 1 if report["status"] != "passed" else 0


if __name__ == "__main__":
    raise SystemExit(main())
