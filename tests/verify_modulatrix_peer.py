"""Synthetic loopback only. No setup, registry, firewall or real release payloads."""
import hashlib, json, os, shutil, subprocess, sys, tempfile
from pathlib import Path
from verify_torrent_sharing import va, build_torrent_manifest, wait_for, read_json

def main():
    base = Path(sys.argv[1]).resolve()
    exe = base / "installer/sharing-runtime/FLUXFORM.Seeder.exe"
    work = Path(tempfile.mkdtemp(prefix="peer-",dir=base))
    payload, _, _ = va.make_fixture(work)
    manifest = build_torrent_manifest(work,payload,18291)
    cache = work / "download-cache"
    cache.mkdir()
    target = work / "acquisition-manifest.json"
    shutil.copyfile(manifest,target)
    data = read_json(target)
    assert all(m["base_url"].startswith("http://127.0.0.1:") for m in data["mirrors"])
    parts = [p for c in data["components"] for p in c["parts"]]
    for part in parts:
        shutil.copyfile(payload/part["name"], cache/part["name"])
    (cache/"private.txt").write_text("excluded")
    state = Path(os.environ["LOCALAPPDATA"])/"FLUXFORM/Sharing"/hashlib.sha256(str(work).upper().encode()).hexdigest()[:24].upper()
    state.mkdir(parents=True)
    cmd = [str(exe),"--manifest",str(target),"--mode","seed","--install-root",str(work),"--cache",str(cache),"--state",str(state)]
    settings = state/"torrent-sharing.json"
    status = state/"status.json"
    subprocess.run(cmd,check=True,timeout=10)
    assert read_json(status)["state"]=="disabled"
    settings.write_text(json.dumps(dict(enabled=True,continue_after_exit=True,upload_limit_kibps=256,consent_version="sharing-v1")))
    child = subprocess.Popen(cmd)
    try:
        def ready():
            if child.poll() is not None:
                raise RuntimeError((state/"seeder.log").read_text()[-500:])
            try:
                return read_json(status)["state"]=="seeding"
            except (OSError,ValueError):
                return False
        wait_for(ready,25,"loopback seeding")
        port = read_json(status)["listen_port"]
        dest = work/"receiver"
        subprocess.run([str(exe),"--mode","acquire","--manifest",str(target),"--cache",str(dest),
            "--state",str(work/"client-state"),"--components","core,voice","--disable-webseeds",
            "--peer","127.0.0.1:"+str(port)],check=True,timeout=60)
        for part in parts:
            assert hashlib.sha256((dest/part["name"]).read_bytes()).hexdigest()==part["sha256"]
        assert not (dest/"private.txt").exists()
        (state/"stop.request").write_text("stop")
        assert child.wait(timeout=10)==0 and read_json(status)["state"]=="stopped"
        print("PASS disabled, peer-only loopback, SHA-256 for",len(parts),"parts, exclusion and stop")
    finally:
        if child.poll() is None:
            child.terminate()
            child.wait(timeout=10)
if __name__=="__main__":
    main()
