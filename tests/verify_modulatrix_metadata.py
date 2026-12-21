"""Rehearse metadata generation from a complete local public-release cache. No network."""
import sys, hashlib, json
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"packaging"))
from build_acquisition_manifest import common_torrent_webseed_layout, build_component_torrent
from verify_torrent_sharing import validate_torrent_metadata

def main():
    home, out = (Path(x).resolve() for x in sys.argv[1:])
    assert out.is_relative_to(Path(__file__).resolve().parent/"generated")
    source = home/"acquisition-manifest.json"
    manifest=json.loads(source.read_text(encoding="utf-8-sig"))
    assert manifest["kind"]=="fluxform-acquisition-manifest"
    name, seeds=common_torrent_webseed_layout(manifest["mirrors"])
    items={}
    for component in manifest["components"]:
        cache=home/"download-cache"
        archive=hashlib.sha256()
        for part in component["parts"]:
            path=cache/part["name"]
            assert path.resolve().parent==cache and path.stat().st_size==part["bytes"]
            digest=hashlib.sha256()
            with path.open("rb") as f:
                while data:=f.read(4*1024*1024):
                    digest.update(data)
                    archive.update(data)
            assert digest.hexdigest()==part["sha256"]
        assert archive.hexdigest()==component["archive"]["sha256"]
        items[component["id"]]=build_component_torrent(component["id"],(cache,component["archive"],component["parts"]),name,seeds,4194304)
        print(component["id"],"archive and parts verified",flush=True)
    manifest["transports"]["bittorrent"]={"enabled":True,"status":"active","protocol":"bittorrent-v1-dht-pex-webseed","piece_length":4194304,"components":items}
    out.write_text(json.dumps(manifest,indent=1),encoding="utf-8")
    validate_torrent_metadata(out,out.with_suffix(".rebuilt.json"))
    print("PASS offline metadata rehearsal",manifest["product"]["version"],flush=True)
if __name__=="__main__":
    main()
