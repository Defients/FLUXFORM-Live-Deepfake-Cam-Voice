import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import ssl
import sys
import tempfile
import time
import urllib.request
import zipfile


ARC_FACE_URL = "https://github.com/neuralchen/SimSwap/releases/download/1.0/arcface_checkpoint.tar"
CHECKPOINTS_URL = "https://github.com/neuralchen/SimSwap/releases/download/1.0/checkpoints.zip"
ARTIFACTS = (
    {
        "id": "arcface-identity",
        "url": ARC_FACE_URL,
        "member": None,
        "target": "vendor/dot/saved_models/simswap/arcface_model/arcface_checkpoint.tar",
        "size": 209280521,
        "sha256": "52ea5ce4902017b77a2bb811dd9a82f57dee3883e06c18a42d288437263c7a20",
    },
    {
        "id": "simswap-generator",
        "url": CHECKPOINTS_URL,
        "member": "people/latest_net_G.pth",
        "target": "vendor/dot/saved_models/simswap/checkpoints/people/latest_net_G.pth",
        "size": 220243703,
        "sha256": "24caf144e9aabd5acd1127b06f13ed3528240adb9e747d77a94ac3f33e672330",
    },
)


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def verified(path, artifact):
    return path.is_file() and path.stat().st_size == artifact["size"] and sha256_file(path) == artifact["sha256"]


def write_status(path, state):
    if not path:
        return
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(state, indent=1) + "\n", encoding="utf-8")
    os.replace(str(temporary), str(path))


def tls_context():
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    try:
        import certifi
        context.load_verify_locations(certifi.where())
    except Exception:
        context.load_default_certs()
    context.check_hostname = True
    context.verify_mode = ssl.CERT_REQUIRED
    return context


def download(url, target, status_path, artifact_id):
    request = urllib.request.Request(url, headers={"User-Agent": "FLUXFORM-FirstRunSetup/1.0"})
    temporary = Path(str(target) + ".part")
    downloaded = 0
    last_write = 0.0
    with urllib.request.urlopen(request, timeout=60, context=tls_context()) as response, open(temporary, "wb") as output:
        total = int(response.headers.get("Content-Length") or 0)
        while True:
            block = response.read(1024 * 1024)
            if not block:
                break
            output.write(block)
            downloaded += len(block)
            now = time.time()
            if now - last_write >= 0.5:
                print("%s: %.1f MiB" % (artifact_id, downloaded / 1048576.0), flush=True)
                write_status(status_path, {"state": "downloading", "artifact": artifact_id,
                                           "bytes_done": downloaded, "bytes_total": total})
                last_write = now
    os.replace(str(temporary), str(target))
    return downloaded


def install_bytes(source, target, artifact):
    target = Path(target)
    target.parent.mkdir(parents=True, exist_ok=True)
    staged = target.with_name(target.name + ".first-run-stage")
    shutil.copyfile(str(source), str(staged))
    if staged.stat().st_size != artifact["size"] or sha256_file(staged) != artifact["sha256"]:
        try:
            staged.unlink()
        except OSError:
            pass
        raise RuntimeError(artifact["id"] + " did not match the pinned bytes after staging")
    os.replace(str(staged), str(target))


def extract_member(archive_path, suffix, output_path):
    suffix = suffix.lower().replace("\\", "/")
    matches = []
    with zipfile.ZipFile(str(archive_path)) as archive:
        for name in archive.namelist():
            normalized = name.lower().replace("\\", "/")
            if normalized.endswith(suffix):
                matches.append(name)
        if len(matches) != 1:
            raise RuntimeError("checkpoints.zip did not contain exactly one " + suffix)
        with archive.open(matches[0], "r") as source, open(output_path, "wb") as output:
            shutil.copyfileobj(source, output, 1024 * 1024)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True)
    parser.add_argument("--status-json", default="")
    args = parser.parse_args()
    root = Path(args.root).resolve()
    status_path = args.status_json or None
    state = {"state": "running", "root": str(root)}
    write_status(status_path, state)
    try:
        missing = []
        for artifact in ARTIFACTS:
            target = root / artifact["target"]
            if not verified(target, artifact):
                missing.append(artifact)
        if not missing:
            state.update({"state": "passed", "already_installed": True})
            write_status(status_path, state)
            print("FLUXFORM core visual model checkpoints are already verified.", flush=True)
            return 0
        print("FLUXFORM first-run core visual model setup", flush=True)
        print("Downloading official SimSwap release artifacts; every installed file is hash-verified.", flush=True)
        print("GPEN restoration is not installed by this step; degraded SimSwap mode remains available when that provider is absent.", flush=True)
        with tempfile.TemporaryDirectory(prefix="fluxform-first-run-") as temporary:
            temp = Path(temporary)
            for artifact in missing:
                target = root / artifact["target"]
                if artifact["member"] is None:
                    download_path = temp / Path(artifact["target"]).name
                    state.update({"state": "downloading", "artifact": artifact["id"]})
                    write_status(status_path, state)
                    download(artifact["url"], download_path, status_path, artifact["id"])
                    source = download_path
                else:
                    archive_path = temp / "checkpoints.zip"
                    if not archive_path.exists():
                        state.update({"state": "downloading", "artifact": "simswap-checkpoints-archive"})
                        write_status(status_path, state)
                        download(artifact["url"], archive_path, status_path, "simswap-checkpoints-archive")
                    source = temp / "latest_net_G.pth"
                    state.update({"state": "extracting", "artifact": artifact["id"]})
                    write_status(status_path, state)
                    extract_member(archive_path, artifact["member"], source)
                state.update({"state": "verifying", "artifact": artifact["id"]})
                write_status(status_path, state)
                if source.stat().st_size != artifact["size"] or sha256_file(source) != artifact["sha256"]:
                    raise RuntimeError(artifact["id"] + " did not match the pinned upstream bytes; nothing was installed")
                install_bytes(source, target, artifact)
                print(artifact["id"] + ": verified and installed", flush=True)
        state.update({"state": "passed", "already_installed": False})
        write_status(status_path, state)
        print("FLUXFORM first-run visual model setup completed.", flush=True)
        return 0
    except Exception as exc:
        state.update({"state": "failed", "error": type(exc).__name__ + ": " + str(exc)})
        write_status(status_path, state)
        print(state["error"], file=sys.stderr, flush=True)
        return 1


if __name__ == "__main__":
    sys.exit(main())
