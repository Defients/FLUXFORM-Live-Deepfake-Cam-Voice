import hashlib
import importlib.util
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MODULE = ROOT / "voxtrix" / "worker" / "model_assets.py"

spec = importlib.util.spec_from_file_location("model_assets", MODULE)
model_assets = importlib.util.module_from_spec(spec)
spec.loader.exec_module(model_assets)


def check(name, condition, detail=""):
    if not condition:
        raise AssertionError(name + (" -> " + detail if detail else ""))
    print("PASS", name)


def main():
    with tempfile.TemporaryDirectory() as temp_dir:
        temp = Path(temp_dir)
        assets = temp / "assets"
        source = temp / "source-rmvpe.pt"
        payload = b"pinned-rmvpe-model"
        source.write_bytes(payload)
        model_assets.RMVPE_URL = source.as_uri()
        model_assets.RMVPE_BYTES = len(payload)
        model_assets.RMVPE_SHA256 = hashlib.sha256(payload).hexdigest()

        try:
            model_assets.ensure_rmvpe_asset(assets, allow_download=False)
        except RuntimeError as exc:
            check("missing asset requires explicit download", "explicit runtime download" in str(exc), str(exc))
        else:
            raise AssertionError("missing asset unexpectedly installed without opt-in")

        target = model_assets.ensure_rmvpe_asset(assets, allow_download=True)
        check("download installed expected path", target == assets / "rmvpe" / "rmvpe.pt", str(target))
        check("downloaded bytes match", target.read_bytes() == payload)
        check("existing asset verifies", model_assets.ensure_rmvpe_asset(assets) == target)

        target.write_bytes(b"tampered")
        try:
            model_assets.ensure_rmvpe_asset(assets, allow_download=True)
        except RuntimeError as exc:
            check("mismatched cache refuses silent replacement", "does not match the pinned" in str(exc), str(exc))
        else:
            raise AssertionError("mismatched cache unexpectedly accepted")

    print("model asset helper verification passed")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print("FAIL", exc, file=sys.stderr)
        sys.exit(1)
