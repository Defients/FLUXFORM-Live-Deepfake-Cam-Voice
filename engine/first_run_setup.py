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

# Upstream GPEN restoration is license-restricted and is never redistributed by
# FLUXFORM. First-run setup acquires the pristine upstream implementation files
# (sensity-ai/dot at a pinned commit) and the author's published weights on
# behalf of the user; every byte is verified against pinned hashes before use.
GPEN_UPSTREAM_COMMIT = "64cb9db61047b3e7566613960e94653581489c55"
GPEN_UPSTREAM_BASE = "https://raw.githubusercontent.com/sensity-ai/dot/" + GPEN_UPSTREAM_COMMIT + "/"
GPEN_WEIGHTS_BASE = "https://public-vigen-video.oss-cn-shanghai.aliyuncs.com/robin/models/"

GPEN_SOURCE_FILES = (
    ("src/dot/gpen/__init__.py", 23, "d682cbdb4c8b07518bf486c58990fc391783aa20a916bfb27ad211eb1d5c3642"),
    ("src/dot/gpen/__init_paths.py", 421, "47e95371971e2c7b7f7577b5c524908fc09f92a6359379a770cd009a32795aa5"),
    ("src/dot/gpen/align_faces.py", 7726, "514f78a1383ed65861f8636ae2851773c6907218216d509d3e95c704e9354558"),
    ("src/dot/gpen/face_enhancement.py", 4971, "63e8b06905b38b798bec7b159b47bfd840e2fb0aef12c3d608a57e174d88869f"),
    ("src/dot/gpen/face_model/__init__.py", 23, "d682cbdb4c8b07518bf486c58990fc391783aa20a916bfb27ad211eb1d5c3642"),
    ("src/dot/gpen/face_model/face_gan.py", 2477, "ffd0176aa6d374bc31265536fb8d8b7732467aff6cbd77bea70a690e4ec6ccc4"),
    ("src/dot/gpen/face_model/model.py", 21666, "c50c54f09101dbacf8a8bbfb5764afd41d44d96f6a07a794ae258d5b98d0975a"),
    ("src/dot/gpen/face_model/op/__init__.py", 117, "59dac696cefe420299ddf2d6781b420a508cccd711eb5d50f32667dc3494ef51"),
    ("src/dot/gpen/face_model/op/fused_act.py", 3008, "3e1780b937156ff9917c925b06c8f5a3db981b3e151a758406412ea627b3e5f5"),
    ("src/dot/gpen/face_model/op/fused_act_v2.py", 1078, "28c724796b41b837920793fd944af11244b5058df8441bf6b0fca649d272fc5d"),
    ("src/dot/gpen/face_model/op/upfirdn2d.py", 5111, "b8d23965169ccbe3aef98272efc7710a00c32de956e327bb360603b0561f81c2"),
    ("src/dot/gpen/face_model/op/upfirdn2d_v2.py", 1675, "f5a6d4d54537d1860c4b130a8b23cafd2593731bdf200f5973a897a8bfb40b49"),
)


def restoration_artifacts():
    artifacts = []
    for relpath, size, sha256 in GPEN_SOURCE_FILES:
        slug = relpath.split("gpen/", 1)[-1].replace(".py", "").replace("/", "-").replace("_", "-").strip("-")
        artifacts.append({
            "id": "restoration-source-" + slug,
            "url": GPEN_UPSTREAM_BASE + relpath,
            "member": None,
            "target": "vendor/dot/" + relpath,
            "size": size,
            "sha256": sha256,
        })
    artifacts.append({
        "id": "restoration-weights-gpen-bfr-256",
        "url": GPEN_WEIGHTS_BASE + "GPEN-BFR-256.pth",
        "member": None,
        "target": "vendor/dot/saved_models/gpen/weights/GPEN-BFR-256.pth",
        "size": 75573183,
        "sha256": "56ba6ed9d19e1e1c2ec36bc63e1ef9d54ed1bc544b4f8f0769222660d255ddc5",
    })
    artifacts.append({
        "id": "restoration-weights-retinaface-r50",
        "url": GPEN_WEIGHTS_BASE + "RetinaFace-R50.pth",
        "member": None,
        "target": "vendor/dot/saved_models/gpen/weights/RetinaFace-R50.pth",
        "size": 109497761,
        "sha256": "6d1de9c2944f2ccddca5f5e010ea5ae64a39845a86311af6fdf30841b0a5a16d",
    })
    return tuple(artifacts)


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
) + restoration_artifacts()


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
            print("FLUXFORM visual model artifacts are already verified.", flush=True)
            return 0
        print("FLUXFORM first-run visual model setup", flush=True)
        print("Downloading official SimSwap release artifacts and the upstream GPEN restoration provider;", flush=True)
        print("every installed file is hash-verified against pinned upstream bytes before use.", flush=True)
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
