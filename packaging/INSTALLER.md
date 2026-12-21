# FLUXFORM bootstrap installers

FLUXFORM's installable payload is multi-GiB because it carries the portable Python/PyTorch/CUDA runtime. The installers are therefore **network bootstrappers**: the installer itself is small, while the payload is acquired, resumed, hash-verified, concatenated in memory, extracted, and installed by a shared acquisition engine.

The installer never trades size for integrity. A bootstrapper under 100 MiB does not mean FLUXFORM is under 100 MiB; a complete core+voice installation still downloads about 6.59 GiB compressed and needs substantially more free space during extraction.

## Artifacts

| Artifact | Family | Typical size | User experience |
|---|---|---:|---|
| `FLUXFORM-Setup-<version>.exe` | NSIS | ~0.4 MiB | Native component page; VOXTRIX voice can be unchecked |
| `FLUXFORM-Bundle-<version>.exe` | WiX Burn bootstrapper | ~3.8 MiB | FLUX//INITIATRIX guided first-contact UI; installs core+voice |
| `FLUXFORM.Acquisition.exe` | shared engine | ~0.15 MiB | embedded/copied by wrappers; not normally distributed alone |

Both wrappers are thin shells around the same engine. Neither reimplements download, resume, archive assembly, extraction, upgrade preservation, or selective uninstall logic independently. Both also use the generated multi-resolution `installer-icon.ico` derived from the root `ff-install.jpg`/`ff-install.jpeg` artwork for executable and taskbar identity.

## Security and integrity model

1. The wrapper carries only the acquisition engine and a release-manifest URL.
2. The engine downloads the JSON acquisition manifest over HTTPS.
3. Every archive part has a byte count and SHA-256 pin in the manifest.
4. Existing partial downloads are reused only when their length is plausible; completed parts must match their pinned SHA-256 before use.
5. After all parts for a component are present, the concatenated byte stream itself is verified against the archive SHA-256 before extraction.
6. ZIP entries are extracted through a canonical-path guard. Absolute paths, drive-qualified paths, parent traversal, and duplicate/conflicting entries are rejected.
7. The extraction reads directly from the verified part files through a concatenated stream. It does not first write a second multi-GiB assembled ZIP copy.
8. The cache is deleted after success unless `--keep-cache` is passed.

Plain HTTP is rejected except loopback HTTP in deterministic tests. The manifest is schema-validated and payload-hash-pinned, but this first implementation is **not cryptographically signed as a document**. HTTPS and the release host are the manifest-authenticity boundary; Authenticode signing of installers and/or manifest signing remain hardening work, especially because current release executables are unsigned. In-app update checks inherit exactly this boundary: the application trusts only the fixed GitHub Releases manifest endpoint, validates the schema/version locally, and still requires explicit operator confirmation before any payload download or file replacement. Automatic checking never implies automatic installation. Manifest signing/Authenticode should be treated as release hardening rather than optional polish before broad distribution.

## Disk-space requirement

The installer preflights free space before downloading. For a complete core+voice installation, approximate requirements are:

- compressed parts while downloading: **6.59 GiB**
- uncompressed extracted tree: **about 10.25 GiB**
- safety margin and upgrade preservation: additional hundreds of MiB or more

Peak usage can therefore exceed **17 GiB** before cache cleanup. On upgrade, preserved user-controlled state can temporarily increase the requirement. The exact amount is calculated from the manifest rather than hardcoded.

## Install location and scope

Both supported wrappers default to `C:\Program Files\FLUXFORM` on 64-bit Windows and require elevation during installation. The NSIS wrapper requests administrator execution, and the Burn acquisition package is marked per-machine; Burn elevates when applying the package.

Installed-state records are written to `HKLM\Software\FLUXFORM`, and elevated installations place Start Menu shortcuts in the all-users Programs folder. Direct, non-elevated acquisition-engine runs retain an HKCU fallback for deterministic testing, but the supported installer path is the elevated machine-wide installation.

Because FLUXFORM retains its portable application-state layout beneath `app\`, the acquisition engine grants the built-in Users group modify access only to the known mutable state directories (`settings`, `identities`, `faces`, `recordings`, `diagnostics`, `profiles`, and `voxtrix\voices`) when the target is beneath Program Files. Application binaries and other payload files retain the standard protected Program Files ACL. `InstallFolder` remains overridable for explicitly managed deployments and deterministic tests.

## User-state boundary

Upgrade replaces application payload while preserving user-controlled state. FLUXFORM v1.1 reuses this same engine for explicit in-app updates: the application downloads only the acquisition manifest when checking, then — after operator confirmation and application shutdown — launches a copy of the acquisition helper outside the running tree. Machine-wide installations use the protected root helper with one UAC elevation; portable installations use the payload-local `updater\FLUXFORM.Updater.exe` copy and a sibling `<portable-root>.update-work` workspace. Update mode waits for the owning process, supports `--target-app-root` for portable roots, preserves the detected voice/vcam component selection, skips machine registration and camera-driver re-registration where appropriate, and leaves the update result/log as machine-readable evidence. Selective uninstall removes application payload while preserving the same state classes. The manifest's preservation rules currently cover:

- `settings/`
- `identities/`
- `faces/`
- `recordings/`
- `diagnostics/`
- `profiles/*.json`
- `voxtrix/worker/rvc_core/assets/rmvpe/`
- `voxtrix.backup-*`
- `vendor/dot/saved_models/` (user-acquired checkpoints and weights)
- `vendor/dot/src/dot/gpen/__init__.py`, `__init_paths.py`, `align_faces.py`, `face_enhancement.py` and `face_model/` (user-acquired restoration implementation files)

Do not broaden or narrow these rules casually; they encode the same boundary used by the release-update process.

## Building

All commands are run from the repository root. The scripts use only the inbox .NET Framework compiler and portable, hash-pinned copies of NSIS 3.13 and WiX 3.14.1 under `dist/build-tools`. No machine-wide NSIS or WiX installation is required.

### 1. Build the acquisition engine only

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File packaging\installer\Build-Acquisition.ps1
```

Produces:

- `dist\installer\FLUXFORM.Acquisition.exe` (GUI subsystem progress dialog)
- `dist\installer\FLUXFORM.Acquisition.Console.exe` (console diagnostics)

### 2. Build the NSIS installer

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File packaging\installer\Build-NSIS.ps1
```

Output: `dist\installer\FLUXFORM-Setup-<version>.exe` plus a `.sha256.txt` sidecar.

### 3. Build the WiX Burn bootstrapper

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File packaging\installer\Build-WixBundle.ps1
```

Output: `dist\installer\FLUXFORM-Bundle-<version>.exe` plus a `.sha256.txt` sidecar.

Both wrapper scripts infer the version from `src/Assembly.cs` and default the manifest URL to the GitHub release asset location for that version. Override it while testing:

```powershell
-ManifestUrl http://127.0.0.1:8765/fluxform-acquisition-manifest.json
```

Non-loopback plain HTTP is refused.

## Generating the release acquisition manifest

After the canonical multipart release assets exist in a candidate directory:

```bash
./runtime/python.exe -B packaging/build_acquisition_manifest.py \
  --candidate artifacts/candidates/<build-id> \
  --base-url https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v<version>/ \
  --version <version> \
  --build-id <build-id> \
  --voice-default \
  --output dist/installer/fluxform-acquisition-manifest.json
```

Use `--skip-content-verify` only when the candidate's `.parts.json` records were themselves produced and validated by the release pipeline. Without that flag the builder rehashes the local payload files, which is slower but stronger.

Upload these assets to the same GitHub release:

- all `*.partNNN` files already used by the manual release flow
- `fluxform-acquisition-manifest.json`
- `FLUXFORM-Setup-<version>.exe` and its `.sha256.txt`
- `FLUXFORM-Bundle-<version>.exe` and its `.sha256.txt`

`fluxform-acquisition-manifest.json` is also the in-app update feed. Publish it as a release asset on the release marked **Latest**; the application checks `releases/latest/download/fluxform-acquisition-manifest.json` so no mutable redirect or separate update service is required. The payload URLs inside the manifest must remain the versioned release-asset URLs generated for that release. If a release is not marked Latest, in-app clients will continue to see the older manifest.

Do not upload `FLUXFORM.Acquisition.exe` as a required user-facing artifact; it is embedded in the wrappers and in the application payload's update helper.

The v1.0.2 real-release metadata was checked against the live GitHub assets: range requests return HTTP 206 after GitHub's release-asset redirect, so resumable downloads are compatible with that host.

## Validation

Deterministic small-fixture validation of the acquisition engine:

```bash
./runtime/python.exe -B tests/verify_acquisition.py
./runtime/python.exe -B tests/verify_torrent_sharing.py
```

The acquisition regression covers multipart installation, direct concatenated extraction, resume, hash failure, optional component inclusion/exclusion, upgrade state preservation, loopback-only HTTP policy, ZIP traversal rejection, machine-readable progress records, pre-signalled cooperative cancellation, delete-all cancellation, stale-operation cancellation immunity, portable target-root update mode with owner-process waiting and registration suppression, and selective uninstall. The torrent regression additionally covers deterministic trackerless metadata, exact payload-file allowlists, hybrid web-seed installation, default-off quiet behavior, manual loopback peer transfer with web seeds disabled, stop-file lifecycle, cache retention policy, and uninstall removal of sharing artifacts.

Static/artifact validation of both installer families:

```bash
./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts
```

This validates wrapper boundaries, uninstall ordering, pinned toolchain hashes, HTTPS policy, output sizes below 100 MiB, hash sidecars, and the generated real-release manifest when present.

The wrapper artifacts were also exercised end-to-end against the deterministic loopback fixture:

- NSIS silent install, payload extraction, voice inclusion, and selective uninstall
- WiX Burn quiet install with an overridden `InstallFolder`, Start Menu shortcut creation, voice inclusion, quiet uninstall, payload removal, and user-state preservation

These fixture tests do not download the real multi-GiB release. Before public release, run one networked installation against the actual manifest on a machine with sufficient free space.


### INITIATRIX audit capture

The managed bundle supports a developer-only real-window audit harness. It does not install or plan an installation; it captures the actual window pages and exits:

```bash
FLUXFORM_INITIATRIX_AUDIT="$(pwd -W)/dist/initiatrix-audit" ./dist/installer/FLUXFORM-Bundle-<version>.exe
```

The output contains `01-contact.png` through `10-error.png` plus `audit.json`. Set `FLUXFORM_INITIATRIX_NOANIM=1` to validate reduced-motion behavior. Static validation is:

```bash
./runtime/python.exe -B tests/verify_initiatrix.py --audit dist/initiatrix-audit --bundle dist/installer/FLUXFORM-Bundle-1.1.3.exe
```

## Installer behavior notes

### NSIS

- Shows a components page.
- VOXTRIX voice is selected by default but can be unchecked.
- `/S` performs a silent installation.
- `/D=<path>` can select an installation directory in silent mode.
- The default target is `C:\Program Files\FLUXFORM`; the wrapper requests administrator execution and writes Apps & Features registration under HKLM.
- Interactive setup includes a peer-assisted distribution consent page. Sharing is unchecked by default and Next is disabled for approximately three seconds. The disclosure covers peer IP visibility, bandwidth use, cache use, and the exact public-release-only data boundary.
- Silent installation defaults sharing off. Explicit managed-deployment overrides are `/TORRENTSHARING=on`, `/TORRENTBACKGROUND=on`, and `/TORRENTLOGON=on`; absent or invalid values remain off. Logon startup and continuation-after-exit are independent controls.
- The uninstaller invokes the acquisition engine first, so payload removal follows the same selective user-state-preservation rules; only then does NSIS remove wrapper files and registration.

### WiX Burn bundle

This is intentionally **not** a raw MSI custom action. Windows Installer custom actions are a poor boundary for multi-GiB resumable network acquisition, cancellation, progress, and rollback. The Burn bundle chains the acquisition engine as an `ExePackage` and registers the bundle in Apps & Features.

- The bundle uses FLUX//INITIATRIX, a custom managed bootstrapper UI, not the stock hyperlinked-license UI. Its executable/package icon and managed-window taskbar icon use the generated `installer-icon.ico` derived from the root installation artwork. It is a borderless dark Fluent/FLUXFORM visual system using the product palette, Creature display typography, approved brand art, and genuine application captures.
- The interactive guided flow covers first contact, a six-step cropped genuine-application feature carousel, identity anatomy, configuration, system readiness, sharing consent, assembly progress, completion, maintenance, and error recovery. The shell reserves a separated footer for consistent navigation across pages. First-contact trust signals use a single authored iconographic rail rather than plain floating text. Typography is intentionally layered: Creature display type for headings, Georgia editorial italics for expressive secondary copy, Segoe UI for primary readable copy, and Consolas for technical/status data, with mixed-weight mixed-color rich lines where emphasis matters. Custom buttons paint opaque state-specific surfaces so underlying page text cannot bleed through on hover. Nonessential education is skippable through Express setup.
- Configuration reports exact compressed/uncompressed payload sizes when the release manifest probe succeeds, distinguishes core and voice components, supports long paths, and states the user-state preservation boundary. Readiness distinguishes blockers from recommendations and does not make performance promises.
- Acquisition writes `install-progress.json`; INITIATRIX polls it for phase, byte accounting, and completion. The Cancel control opens a custom consistent keep-or-delete dialog. INITIATRIX writes a machine-readable `install-cancel.request` beneath `C:\ProgramData\FLUXFORM` (outside the protected install root), so cancellation works even when installing to Program Files. Every install operation receives a unique operation identifier; stale cancellation files from prior attempts are ignored and cannot make a retry cancel instantly. Acquisition stops at a safe boundary, then either retains verified partial files for resume or deletes the entire install root before the bundle exits. The acquisition engine still exits with its distinct cancellation code so Burn does not register the interrupted installation as successful; INITIATRIX recognizes the matching cancellation request and closes without presenting it as an acquisition failure.
- Keyboard support includes tab-focusable controls, Enter/Right for continue, Left for back, and Escape for cancel/close. Windows reduced-motion settings and `FLUXFORM_INITIATRIX_NOANIM=1` disable ambient animation.
- The interactive flow exposes install folder, optional voice inclusion, and the same default-off delayed sharing consent page as NSIS. The recommended default is `C:\Program Files\FLUXFORM`, with the acquisition package marked per-machine and installed-state discovery under the 64-bit HKLM view.
- Quiet installations can override behavior with `InstallFolder=<path>`, `InstallVoice=on|off`, `TorrentSharing=on|off`, `TorrentContinueAfterExit=on|off`, `TorrentStartAtLogon=on|off`, and `TorrentUploadLimitKbps=<n>`. Omitting torrent variables leaves sharing off; quote values containing backslashes or spaces.
- Uninstall uses the install root recorded by the acquisition engine, stops/removes sharing authorization, and preserves user-controlled state.

## Hosting

GitHub Releases is the intended cost-free primary host because the existing release is already split into sub-2-GiB assets and GitHub supports range requests through its release-asset redirects. Cloudflare R2 or another HTTPS mirror can be added by repeating `--base-url`; mirrors must serve byte-identical files because the same SHA-256 pins apply to every mirror.

## BitTorrent sharing behavior and boundary

BitTorrent is implemented as an opt-in hybrid transport, not a replacement for verified HTTPS acquisition.

Architecture:

- One trackerless BitTorrent v1 torrent is generated deterministically for each payload component.
- Each torrent contains only that component's flat public release `*.partNNN` files. It never contains the extracted application tree or user-controlled directories.
- DHT and peer exchange are enabled; local peer discovery and automatic router port forwarding are disabled. Listening ports are randomized.
- Manifest HTTPS mirrors become BEP 19 web seeds. The existing per-part SHA-256 verification and assembled-archive SHA-256 verification remain mandatory after torrent acquisition.
- MonoTorrent 3.0.2 and its dependency closure are pinned by exact version/hash in `Build-TorrentRuntime.ps1`; the helper is compiled for .NET Framework 4.7.2 as `FLUXFORM.Seeder.exe`.
- BitTorrent's SHA-1 piece hashes are only the swarm piece-integrity mechanism and are never a substitute for the release SHA-256 pins.

Consent and lifecycle:

- Interactive NSIS and Burn setup default sharing off, disclose peer IP visibility/bandwidth/cache use, and disable progression for approximately three seconds.
- Quiet/silent installation defaults off. Explicit installer variables/options are required to opt in.
- FLUXFORM Settings includes a Sharing section with enable/disable, continuation-after-exit, logon startup, upload-rate limit, helper status/cache accounting, cache opening, cache clearing, and helper restart controls.
- Normal sharing runs only while FLUXFORM is open. Continuation after exit and Windows-logon startup are separate default-off controls.
- Upload is unlimited by default once explicitly enabled; a rate limit can be configured in Settings.
- The helper uses a per-user/per-installation mutex plus pid/status files to avoid duplicate seeders. Stop requests, disabled settings, and parent-exit policy terminate it.
- Clearing the cache is blocked while sharing is enabled so the helper cannot silently redownload the payload.

Data boundary: only public release payload parts are shared. Settings, identities, faces, voice data, recordings, diagnostics, logs, and other user-controlled data are never included in the torrents.

Legal/provenance boundary: torrent participation makes users redistribution sources rather than mere downloaders. The owner accepted this deployment risk, but this is not legal clearance. CUDA/cuDNN/model-rights/provenance caveats documented elsewhere in the repository remain applicable and must not be represented as resolved.

Deployment layout beneath the install root:

- `download-cache/` — verified payload parts retained only when sharing is enabled or an install fails/resume is needed
- `torrent-state/` — fast-resume/status/pid/stop state
- `sharing-runtime/` — pinned MonoTorrent helper runtime and license texts
- `acquisition-manifest.json` — validated manifest copy needed by the helper

Uninstall removes sharing cache/state/runtime, the persisted manifest, and the Windows Run entry while retaining the existing user-data preservation semantics.
