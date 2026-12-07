"""Generate COMMERCIALIX provenance artifacts from the packaged runtime."""
import datetime
import email
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SITE_PACKAGES = ROOT / "dist" / "PORTABLE" / "FLUXFORM" / "runtime" / "Lib" / "site-packages"


def classification(license_text):
    text = (license_text or "").lower()
    if "non-commercial" in text or "academic" in text:
        return "restricted"
    if any(token in text for token in ("mit", "bsd", "apache", "boost", "hpnd", "unlicense", "psf", "mpl")):
        return "eligible-with-obligations"
    return "unverified"


def package_components():
    rows = []
    for dist in sorted(SITE_PACKAGES.glob("*.dist-info")):
        meta = dist / "METADATA"
        if not meta.exists():
            continue
        msg = email.message_from_bytes(meta.read_bytes())
        license_text = (msg.get("License-Expression") or msg.get("License") or "").strip()
        name = msg.get("Name") or dist.name.split("-")[0]
        rows.append({
            "type": "library",
            "scope": "runtime",
            "name": name,
            "version": msg.get("Version") or "",
            "licenses": [license_text] if license_text else [],
            "classification": classification(license_text),
            "evidence": str(dist.relative_to(ROOT)),
            "notes": (msg.get("Summary") or "")[:180],
        })
    return rows


def model_components():
    models = [
        ("SimSwap 224 generator checkpoint", "latest_net_G.pth", "CC-BY-NC 4.0 / non-commercial public notice", "replacement-required", "saved_models/simswap/checkpoints/people/latest_net_G.pth", "24caf144e9aabd5acd1127b06f13ed3528240adb9e747d77a94ac3f33e672330"),
        ("SimSwap ArcFace identity checkpoint", "arcface_checkpoint.tar", "InsightFace/ArcFace-style public model terms are research/non-commercial; exact artifact provenance unresolved", "replacement-required", "saved_models/simswap/arcface_model/arcface_checkpoint.tar", "52ea5ce4902017b77a2bb811dd9a82f57dee3883e06c18a42d288437263c7a20"),
        ("BiSeNet face parsing checkpoint", "79999_iter.pth", "MIT implementation claims exist, but training-data/downstream terms are uncertain", "unverified", "saved_models/simswap/parsing_model/checkpoint/79999_iter.pth", "468e13ca13a9b43cc0881a9f99083a430e9c0a38abd935431d1c28ee94b26567"),
        ("GPEN-BFR-256 restoration checkpoint", "GPEN-BFR-256.pth", "Academic/non-commercial notices; exact redistribution grant unresolved", "replacement-required", "saved_models/gpen/weights/GPEN-BFR-256.pth", "56ba6ed9d19e1e1c2ec36bc63e1ef9d54ed1bc544b4f8f0769222660d255ddc5"),
        ("RetinaFace-R50 detector checkpoint", "RetinaFace-R50.pth", "InsightFace public model terms are research/non-commercial", "replacement-required", "saved_models/gpen/weights/RetinaFace-R50.pth", "6d1de9c2944f2ccddca5f5e010ea5ae64a39845a86311af6fdf30841b0a5a16d"),
    ]
    rows = []
    for name, _file, license_text, cls, path, sha in models:
        rows.append({
            "type": "machine-learning-model",
            "scope": "runtime",
            "name": name,
            "version": "pinned",
            "licenses": [license_text],
            "classification": cls,
            "evidence": "vendor/dot/" + path,
            "hashes": [{"alg": "SHA-256", "content": sha}],
            "notes": "Hash-pinned and startup-verified by engine/portable_runtime.py.",
        })
    return rows


def platform_components():
    return [
        {"type": "application", "scope": "product", "name": "FLUXFORM PORTAL", "version": "0.3.0-b3", "licenses": ["Outbound project license pending maintainer selection"], "classification": "unverified", "evidence": "src/Assembly.cs", "notes": "Private local integration work; no public license currently selected."},
        {"type": "framework", "scope": "runtime", "name": "Python", "version": "3.8.20 x64", "licenses": ["PSF license family"], "classification": "eligible-with-obligations", "evidence": "runtime/LICENSE_PYTHON.txt", "notes": "Embedded private runtime."},
        {"type": "framework", "scope": "runtime", "name": ".NET Framework / WinForms", "version": "system-provided", "licenses": ["Microsoft Windows component terms"], "classification": "eligible-with-obligations", "evidence": "src/*.cs", "notes": "Not bundled as a redistributable runtime."},
        {"type": "hardware-runtime", "scope": "runtime", "name": "NVIDIA CUDA/cuDNN binary libraries through PyTorch cu118 wheels", "version": "CUDA 11.8 era", "licenses": ["NVIDIA redistributable library terms through upstream wheel packaging; exact notices require counsel review"], "classification": "unverified", "evidence": "runtime/Lib/site-packages/torch/lib", "notes": "NVIDIA driver itself is system-provided and not bundled."},
        {"type": "asset", "scope": "demo", "name": "demo-avatar.png", "version": "generated test artifact", "licenses": ["locally generated synthetic artwork"], "classification": "verified-eligible", "evidence": "assets/demo-avatar.png", "notes": "Not personal imagery; still requires responsible-use messaging."},
    ]


def main():
    components = model_components() + package_components() + platform_components()
    sbom = {
        "bomFormat": "CycloneDX-like",
        "specVersion": "commercialix-1",
        "serialNumber": "urn:fluxform:commercialix:2026-11-30",
        "version": 1,
        "metadata": {
            "timestamp": datetime.datetime.utcnow().isoformat(timespec="seconds") + "Z",
            "component": {"type": "application", "name": "FLUXFORM PORTAL", "version": "0.3.0-b3"},
            "tools": ["COMMERCIALIX audit generated from packaged dist-info metadata and file hashes"],
        },
        "components": components,
        "licenseConclusion": "Commercial redistribution is blocked by restricted or unresolved machine-learning model artifacts. Python package licenses are mostly permissive but do not clear model weights.",
    }
    (ROOT / "COMMERCIALIX_SBOM.json").write_text(json.dumps(sbom, indent=2), encoding="utf-8")

    lines = [
        "# COMMERCIALIX License Matrix",
        "",
        "Generated from the actual packaged runtime metadata and hash-pinned model inventory. This is an engineering provenance record, not legal advice.",
        "",
        "| Component | Version | License / public notice evidence | Classification | Release consequence |",
        "|---|---:|---|---|---|",
    ]
    consequence = {
        "verified-eligible": "May be retained, subject to notice preservation.",
        "eligible-with-obligations": "Generally redistributable with attribution/license notice obligations.",
        "restricted": "Blocks commercial/public redistribution.",
        "replacement-required": "Blocks commercial/public redistribution; replace or separately license.",
        "unverified": "Unresolved; do not treat as cleared.",
    }
    for component in components:
        license_text = "; ".join(component.get("licenses") or ["unstated"]).replace("|", "/")
        lines.append("| {} | {} | {} | {} | {} |".format(
            component["name"], component.get("version", ""), license_text,
            component["classification"], consequence.get(component["classification"], "Unresolved.")))
    lines.extend([
        "",
        "## Determination",
        "",
        "The embedded Python package set is predominantly permissive or notice-only. That does **not** clear the machine-learning checkpoints. SimSwap, ArcFace/InsightFace-style recognition, GPEN and RetinaFace artifacts are restricted or unresolved for commercial redistribution. Commercial release must not proceed until rights are obtained or the affected pipeline is replaced/retrained under clear commercial terms.",
    ])
    (ROOT / "COMMERCIALIX_LICENSE_MATRIX.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("wrote COMMERCIALIX_SBOM.json and COMMERCIALIX_LICENSE_MATRIX.md with", len(components), "components")


if __name__ == "__main__":
    main()
