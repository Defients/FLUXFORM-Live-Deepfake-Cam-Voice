#!/usr/bin/env python3
"""Static and optional artifact validation for the FLUXFORM bootstrap installers."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
INSTALLER = ROOT / "packaging" / "installer"
DIST = ROOT / "dist" / "installer"
LIMIT = 100 * 1024 * 1024


def fail(message):
    raise AssertionError(message)


def text(path):
    return path.read_text(encoding="utf-8")


def check_static_sources():
    required = [
        INSTALLER / "Acquisition.cs",
        INSTALLER / "Build-Acquisition.ps1",
        INSTALLER / "Build-NSIS.ps1",
        INSTALLER / "Build-WixBundle.ps1",
        INSTALLER / "FLUXFORM.nsi",
        INSTALLER / "FLUXFORM.Bundle.wxs",
        INSTALLER / "Seeder.cs",
        INSTALLER / "Build-TorrentRuntime.ps1",
        INSTALLER / "FluxformBootstrapper.cs",
        INSTALLER / "BootstrapperCore.config",
        INSTALLER / "Prepare-InitiatrixAssets.ps1",
        ROOT / "packaging" / "build_acquisition_manifest.py",
    ]
    for path in required:
        if not path.is_file():
            fail("missing installer source: " + str(path))

    acq = text(INSTALLER / "Acquisition.cs")
    for token in [
        "SHA256",
        "CheckDiskSpace",
        "CreateStartMenuShortcut",
        "RemoveStartMenuShortcut",
        "ExtractComponent",
        "ConcatenatedReadStream",
        "Hybrid BitTorrent/web-seed acquisition",
        "CopySharingRuntime",
        "TorrentSharingState",
        "--keep-cache",
        "--uninstall",
        "--progress-json",
        "--cancel-file",
        "Registry.LocalMachine",
        "GrantUserStateAccess",
        "BuiltinUsersSid",
        "CommonPrograms",
        "ProgramFiles",
        "DeleteCancelledInstallation",
        "DeleteInstallRootRequested",
    ]:
        if token not in acq:
            fail("Acquisition.cs missing expected implementation token " + token)
    if "AllowAnyHttp" in acq or "http://*" in acq:
        fail("Acquisition.cs appears to permit unrestricted plain HTTP")
    for token in ["VcamPolicy", "--vcam-policy", "TryRegisterVcamDriver", 'completedComponents.Contains("vcam")', "Install-Vcam.ps1"]:
        if token not in acq:
            fail("Acquisition.cs missing virtual-camera component token " + token)

    nsi = text(INSTALLER / "FLUXFORM.nsi")
    for token in ["FLUXFORM.Acquisition.exe", "--manifest", "--select voice", "--skip voice", "SEC_VCAM", "--select vcam", "--skip vcam", "Virtual camera (Windows 11)", "Uninstall-Vcam.ps1", "ExecWait", "WriteUninstaller", "SharingCountdown", "/TORRENTSHARING=", "Help distribute FLUXFORM release packages", "EnableWindow $sharingNextHandle 0", "InstallDir \"$PROGRAMFILES64", "RequestExecutionLevel admin", "SetShellVarContext all", "HKLM \"Software"]:
        if token not in nsi:
            fail("NSIS script missing " + token)
    engine_copy = nsi.find('File "/oname=FLUXFORM.Acquisition.exe"')
    uninstall_engine = nsi.find('--uninstall')
    delete_engine = nsi.find('Delete "$INSTDIR\\FLUXFORM.Acquisition.exe"')
    if min(engine_copy, uninstall_engine, delete_engine) < 0 or not (engine_copy < delete_engine and uninstall_engine < delete_engine):
        fail("NSIS uninstall ordering does not invoke the acquisition engine before removing it")

    wxs = text(INSTALLER / "FLUXFORM.Bundle.wxs")
    for token in ["<Bundle", "ManagedBootstrapperApplicationHost", "InstallVcam", "--vcam-policy", "$(var.BootstrapperDll)", "BootstrapperCore.config", "<ExePackage", "bal:Overridable", "FluxformInstallState", "--uninstall", "TorrentSharing", "TorrentContinueAfterExit", "TorrentStartAtLogon", "--progress-json", "--cancel-file", "--operation-id", "--quiet", "PerMachine=\"yes\"", "Root=\"HKLM\"", "Win64=\"yes\"", "[ProgramFiles64Folder]FLUXFORM", "InstallCancelFile", "InstallOperationId", "CommonAppDataFolder"]:
        if token not in wxs:
            fail("WiX bundle source missing custom managed bootstrapper or sharing token " + token)
    if wxs.count("--vcam-policy") < 2:
        fail("WiX bundle must pass --vcam-policy on both install and repair commands")
    if "WixStandardBootstrapperApplication" in wxs:
        fail("stock WiX bootstrapper cannot implement the required delayed sharing consent UI")
    if "<MsiPackage" in wxs:
        fail("WiX bootstrapper should chain the acquisition engine, not an MSI package")
    if "CustomAction" in wxs:
        fail("complex network acquisition must not be implemented as an MSI custom action")

    boot = text(INSTALLER / "FluxformBootstrapper.cs")
    for token in ["vcamT", "InstallVcam", "option.Checked=true", 'vcamT.Checked=ba.Engine.StringVariables["InstallVcam"]!="off"', 'ba.Engine.StringVariables["InstallVcam"]=vcamT.Checked?"on":"off"' , 'ReadBytes(json,"vcam"', 'AddOption(p,vcamT,54,"Virtual camera"', "option.Text=title", "option.AccessibleDescription=detail"]:
        if token not in boot:
            fail("bootstrapper missing virtual-camera checkbox token " + token)

    nsis_build = text(INSTALLER / "Build-NSIS.ps1")
    wix_build = text(INSTALLER / "Build-WixBundle.ps1")
    if "ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8" not in nsis_build:
        fail("NSIS portable toolchain is not SHA-256 pinned")
    if "6ac824e1642d6f7277d0ed7ea09411a508f6116ba6fae0aa5f2c7daa2ff43d31" not in wix_build:
        fail("WiX portable toolchain is not SHA-256 pinned")
    for script in (nsis_build, wix_build):
        if "100MB" not in script or ".sha256.txt" not in script:
            fail("installer build script lacks size/hash output validation")
        if "ManifestUrl must be HTTPS" not in script:
            fail("installer build script lacks HTTPS manifest policy")

    vcam_builder = text(ROOT / "packaging" / "build_vcam_addon.py")
    for token in ["fluxform-vcam-addon", "vcam-portable-v1", "FLUXFORM/vcam/", "FluxformVcamSource.dll", "Install-Vcam.ps1", "Uninstall-Vcam.ps1"]:
        if token not in vcam_builder:
            fail("vcam payload builder missing " + token)

    manifest_builder = text(ROOT / "packaging" / "build_acquisition_manifest.py")
    for token in ["schema_version", "preserve_user_state", "bittorrent", "loopback", "--enable-bittorrent", "torrent_base64", "url-list", "vcam", "FLUXFORM Camera virtual camera", "--vcam"]:
        if token not in manifest_builder:
            fail("manifest builder missing " + token)


    seeder = text(INSTALLER / "Seeder.cs")
    for token in ["--mode acquire|seed", "AllowPortForwarding = false", "AllowLocalPeerDiscovery = false", "UsePartialFiles = true", "CreateContainingDirectory = false", "ValidateTorrentLayout", "stop.request"]:
        if token not in seeder:
            fail("Seeder.cs missing trust/lifecycle token " + token)
    bootstrapper = text(INSTALLER / "FluxformBootstrapper.cs")
    for token in ["countdownTicks=30", "shareT.Checked=false", "TorrentSharing", "Continue sharing after FLUXFORM exits", "Start the sharing helper when I sign in to Windows", "FLUXFORM   /   SETUP", "RENDER STUDIO", "YOUR FORM", "awaits.", "T.Editorial", "T.Mono", "checkpoint-free",  'AddOption(p,renderT,638,"Render Studio"', 'AddOption(p,voiceT,346,"Voice conversion"', 'option.Checked=true' , 'InstallRender"]=renderT.Checked?"on":"off"' , "SystemParametersInfo", "FluxformManifestUrl", "existingInstall"]:
        if token not in bootstrapper:
            fail("custom Burn bootstrapper missing delayed default-off consent token " + token)
    if "Prepare-InitiatrixAssets.ps1" not in wix_build or "Fluxform.Initiatrix" not in wix_build or "installer-icon.ico" not in wix_build:
        fail("WiX build does not prepare/embed INITIATRIX visual assets")
    if "Save-InstallerIcon" not in text(INSTALLER / "Prepare-InitiatrixAssets.ps1") or "ff-install.jpg" not in text(INSTALLER / "Prepare-InitiatrixAssets.ps1"):
        fail("INITIATRIX asset preparation does not generate the installer taskbar icon")
    if "installer-icon.ico" not in nsis_build:
        fail("NSIS build does not use the generated installer taskbar icon")
    if "System.Management.dll" not in wix_build or "System.Web.Extensions.dll" not in wix_build:
        fail("WiX build missing INITIATRIX framework references")
    runtime_build = text(INSTALLER / "Build-TorrentRuntime.ps1")
    for token in ['id="monotorrent"; version="3.0.2"', 'id="microsoft.netframework.referenceassemblies.net472"', "sha256"]:
        if token not in runtime_build.lower() and token not in runtime_build:
            fail("torrent runtime build is missing pinned dependency token " + token)

    windows_users_root = "C:" + chr(92) + "Users" + chr(92)
    machine_path = re.compile(re.escape(windows_users_root) + r"[^\"']+|/Users/[^\"']+")
    for path in required:
        if path.suffix.lower() in {".cs", ".ps1", ".nsi", ".wxs", ".py"} and machine_path.search(text(path)):
            fail("machine-local path embedded in publishable installer source: " + str(path))
    print("ok - installer sources enforce shared acquisition, verification, HTTPS policy, and thin wrapper boundaries")


def sha256(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def product_version():
    source = (ROOT / "src" / "Assembly.cs").read_text(encoding="utf-8")
    match = re.search(r'AssemblyInformationalVersion\("([^"]+)"\)', source)
    if not match:
        fail("AssemblyInformationalVersion missing from src/Assembly.cs")
    return match.group(1)


def check_artifacts(require):
    version = product_version()
    artifacts = [
        DIST / f"FLUXFORM-Setup-{version}.exe",
        DIST / f"FLUXFORM-Bundle-{version}.exe",
        DIST / "FLUXFORM.Acquisition.exe",
    ]
    existing = [p for p in artifacts if p.is_file()]
    if require and len(existing) != len(artifacts):
        missing = [str(p) for p in artifacts if not p.is_file()]
        fail("required installer artifacts missing: " + ", ".join(missing))
    if not existing:
        print("skip - installer artifacts not present; run Build-NSIS.ps1 and Build-WixBundle.ps1")
        return
    for path in existing:
        size = path.stat().st_size
        if size >= LIMIT:
            fail("{} is {} bytes, not below 100 MiB".format(path, size))
        if path.name.startswith("FLUXFORM-"):
            sidecar = Path(str(path) + ".sha256.txt")
            if not sidecar.is_file():
                fail("missing hash sidecar for " + str(path))
            recorded = sidecar.read_text(encoding="ascii").split()[0].lower()
            if recorded != sha256(path):
                fail("hash sidecar mismatch for " + str(path))
        print("ok - {} is {:.2f} MiB and hash-verified".format(path.name, size / 1024 / 1024))


def check_real_manifest():
    path = DIST / "manifest-test" / "fluxform-acquisition-manifest.json"
    if not path.is_file():
        print("skip - generated real-release manifest fixture not present")
        return
    data = json.loads(path.read_text(encoding="utf-8"))
    if data.get("schema_version") != 1 or data.get("kind") != "fluxform-acquisition-manifest":
        fail("real manifest schema identity is invalid")
    if ((data.get("product") or {}).get("version")) != product_version():
        fail("real manifest product version does not match AssemblyInformationalVersion")
    components = {c["id"]: c for c in data["components"]}
    if "core" not in components:
        fail("real manifest must contain the core component")
    if not set(components) <= {"core", "voice", "vcam"}:
        fail("real manifest contains unexpected components: " + repr(sorted(components)))
    if "vcam" in components and components["vcam"].get("default_selected") is not True:
        fail("vcam component must be default-selected (owner decision: opt-out, not opt-in)")
    for c in components.values():
        if sum(p["bytes"] for p in c["parts"]) != c["archive"]["bytes"]:
            fail("part byte counts do not add up for " + c["id"])
    print("ok - real acquisition manifest binds the current payload archives and multipart hashes")


def main():
    global DIST
    parser = argparse.ArgumentParser()
    parser.add_argument('--dist', type=Path, default=DIST, help='Installer staging directory with manifest-test subdirectory')
    parser.add_argument("--require-artifacts", action="store_true")
    args = parser.parse_args()
    DIST = args.dist.resolve()
    os.chdir(str(ROOT))
    check_static_sources()
    check_artifacts(args.require_artifacts)
    check_real_manifest()
    print("installer packaging validation passed")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print("FAIL: {}".format(exc), file=sys.stderr)
        sys.exit(1)
