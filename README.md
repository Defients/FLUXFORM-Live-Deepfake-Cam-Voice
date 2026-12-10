<p align="center">
  <img src="ff-icon.png" alt="FLUXFORM" width="128" />
</p>

<h1 align="center">FLUXFORM</h1>

<p align="center">
  <strong>REALITY IS EDITABLE.</strong><br/>
  Local-first, real-time identity studio for Windows.<br/>
  <a href="https://fluxform.live">fluxform.live</a>
</p>

<p align="center">
  <a href="https://deffy.me/downloads/FLUXFORM-Setup-1.1.0.exe"><img alt="Download: NSIS installer" src="https://img.shields.io/badge/%E2%AC%87_Setup-NSIS_installer_v1.1.0-2ea44f?style=for-the-badge" /></a>
  <a href="https://deffy.me/downloads/FLUXFORM-Bundle-1.1.0.exe"><img alt="Download: MSI bundle" src="https://img.shields.io/badge/%E2%AC%87_Bundle-MSI_v1.1.0-2ea44f?style=for-the-badge" /></a>
  <a href="https://drive.google.com/file/d/1uZb03zn7_kAzWZGhI4JcMjGI9bugltnN/view?usp=sharing"><img alt="Download: complete zip on Google Drive" src="https://img.shields.io/badge/%E2%AC%87_Complete_Zip-Google_Drive_v1.1.0-2ea44f?style=for-the-badge" /></a>
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%20x64-1a1d24" />
  <img alt="Runtime" src="https://img.shields.io/badge/engine-Python%203.8%20%2B%20CUDA-1a1d24" />
  <img alt="Shell" src="https://img.shields.io/badge/shell-.NET%20WinForms-1a1d24" />
  <img alt="Release" src="https://img.shields.io/badge/release-v1.1.0%20public%20preview-1a1d24" />
  <img alt="License" src="https://img.shields.io/badge/license-Apache--2.0%20(source)-1a1d24" />
</p>

---

FLUXFORM is a local-first, real-time identity studio. It captures a camera,
transforms the live image with locally installed inference models, lets you
refine geometry, restoration, eyes, lips, skin, color, lighting and COSMETRIX
makeup, converts voice locally through the optional VOXTRIX runtime — including
an acoustic-only mode that needs no model, Python or GPU — and publishes clean
output surfaces for creative production.

Everything runs on your machine. There is no telemetry, no cloud inference,
no account, no subscription and no paywall.

![FLUXFORM Studio transforming in real time](docs/screenshots/studio-live-transform.png)

*The Studio during a verified live transformation — captured from the real
inference pipeline driven by the repository's procedural replay fixture
(no human photograph involved). See
[docs/screenshots/README.md](docs/screenshots/README.md) for capture provenance.*

## Capabilities

- **Real-time face transformation** — SimSwap-class generation with pinned,
  hash-verified checkpoints and a fail-closed verified-frame pipeline. Camera
  capture exposes endpoint discovery, advertised/negotiated modes and
  conservative presets.
- **Facial morphology & refinement** — NEOTRIX geometry, complexion and
  temporal stabilization across a 164-parameter registry-backed surface, with
  region presets that apply as single undoable edits and honest
  preset/Custom detection.
- **FLUX//SPECTRIX anatomical awareness** — offline canonical-face inspection
  that shows the anatomical influence of refinement categories and individual
  controls before values are changed; it is never part of live output.
- **COSMETRIX / DERMATRIX** — deterministic cosmetic compositing (makeup,
  ocular, lip and skin work) rendered over final facial geometry without a
  second inference pass. Includes a saved-look library and DERMATRIX hybrid
  blemish removal — conservative automatic detection plus explicit
  click-to-mark targets stored locally, never inside shareable exports.
- **FLUX//HYBRATRIX lighting** — a fused per-channel LUT treatment of the
  finished frame with named presets, strength control and a hold-to-compare
  bypass. Physical camera controls remain separate.
- **FLUX//IDENTITY** — portable local JSON identities bundling the source
  reference, transformation parameters, makeup state and optional voice and
  acoustic settings. One-click apply hot-reloads a complete appearance without
  restarting the camera or visual worker where the architecture permits;
  previews are captured from real transformed output. Exports are
  configuration-only or an explicit portable copy; imports are schema-checked,
  size-limited, hash-checked and never executed. Identities never leave the
  machine.
- **FLUX//GENESIS** — four bundled starter portraits (AEON, LYRA, ORION,
  VESPER) that seed the identity wardrobe on first run and can be deleted or
  restored like any identity.
- **FLUX//DIRECTOR** — an eight-cue live performance rail, collapsed by
  default to reclaim preview space, that fires assigned identities through the
  same verified transition and rollback barrier as the wardrobe. Keyboard
  access (Ctrl+Shift+1 through Ctrl+Shift+8) remains live while the rail is
  hidden.
- **VOXTRIX voice** — optional local voice layer distributed as a separable
  add-on: RVC-class conversion over a native Rust control plane, plus an
  acoustic DSP chain that can run standalone. Four modes — legacy conversion,
  Acoustic (no Python, model or CUDA), Convert and Resonance (conversion +
  acoustic chain) — with presence/room DSP, SONITRIX tonality protection,
  MICPRINT/HUMANIZE, factory presets and speech profiles, monitoring, sync
  delay and an opt-in codec preview on the monitor path only. Fail-closed:
  a conversion failure produces silence, never raw microphone passthrough, and
  a raw program bypass cannot be enabled at all. Voice models remain external
  user data; the RMVPE pitch weight is a pinned, hash-verified user-initiated
  download, never bundled.
- **Clean output** — a dedicated verified-frame output surface for OBS or
  direct capture. Ctrl+B is an explicit operator-controlled unmodified-camera
  comparison with visible state and provenance; it is never an accidental fallback.
  The output menu can also arm a draggable split raw/transformed comparison;
  while it is armed the clean output mirrors the same split so receivers can
  audit the difference, and the Studio warns the operator until it is disarmed.
- **FLUX//TEMPO performance intelligence** — measured FLUXSCOPE telemetry
  turned into a pipeline cost atlas, camera-bound versus processor-bound
  diagnosis and reversible one-click tuning guidance. It reports only measured
  values and never changes a look automatically. Underneath, FLUXCORE's
  launch-ahead overlap mode pipelines detection and GPU work one frame ahead
  with a speculative restoration-residency front — validated for output parity
  within the replayed-packet noise floor.
- **Command palette & guided onboarding** — Ctrl+K searches commands,
  destinations and exact parameters; a skippable, replayable First
  Transformation wizard walks camera selection, face source, first verified
  transform, identity save and receiver hookup.
- **Portable** — the full application runs from a folder. No global Python,
  Conda, CUDA toolkit, installer or administrator launch required.

| GENESIS identity wardrobe | SPECTRIX anatomical inspection | COSMETRIX makeup |
|---|---|---|
| ![Identity wardrobe with the four GENESIS portraits](docs/screenshots/identities-genesis.png) | ![Refinement with SPECTRIX anatomy](docs/screenshots/refinement-spectrix.png) | ![Makeup customize](docs/screenshots/makeup-cosmetrix.png) |

| Split comparison (live) | HYBRATRIX lighting | VOXTRIX voice studio |
|---|---|---|
| ![Split raw/transformed comparison](docs/screenshots/studio-split-comparison.png) | ![HYBRATRIX warm studio treatment](docs/screenshots/hybratrix-lighting.png) | ![Voice studio](docs/screenshots/voxtrix-voice-studio.png) |

| Clean output (live) | Command palette | First run |
|---|---|---|
| ![Clean output window](docs/screenshots/clean-output-window.png) | ![Ctrl+K command palette](docs/screenshots/command-palette.png) | ![Studio first run](docs/screenshots/studio-first-run.png) |

The live-pipeline captures run on the procedural replay fixture; the others
are deterministic UI captures of the real application — see
[docs/screenshots/README.md](docs/screenshots/README.md).

## Download

Prebuilt portable trees are published on the
[Releases](https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases)
page as **public previews** once each artifact clears the release gate:

| Asset | Contents |
|---|---|
| `FLUXFORM-Portable-Win64.zip` | Checkpoint-free core: GUI, embedded CUDA-enabled runtime, audited vendor source/configuration. Visual inference checkpoints are **user-acquired** and not included. Split into `.partNNN` + `.parts.json` when over GitHub's 2 GiB asset limit. |
| `FLUXFORM-VOXTRIX-Addon-Win64.zip` | Optional voice runtime layered onto the base tree (native host, isolated audio runtime, RVC core, owner-attested `deffy` starter voice). |
| `FLUXFORM-Assemble.cmd` · `SHA256SUMS.txt` | One-step reassembly/verification helper and checksums for every published asset. |
| `release-validation.json` · `release-inventory.json` | Validation transcript and privacy/licensing evidence for the exact archives. |

Download every `.partNNN` file and `FLUXFORM-Assemble.cmd` into one folder and
run the helper — it reassembles the parts, verifies the archive hash, extracts
the portable tree and optionally launches `FLUXFORM.exe`. Manual `copy /b`
reassembly plus `packaging/assemble_release_asset.py` verification is
documented in [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md). Releases are
unsigned; verify the published SHA-256 sums.

**Complete bundle mirror:** `FLUXFORM-Complete-v1.1.0-Win64.zip` merges the
base core and the VOXTRIX add-on into one extract-and-run archive — no
multipart assembly — mirrored on the owner's
[Google Drive](https://drive.google.com/file/d/1uZb03zn7_kAzWZGhI4JcMjGI9bugltnN/view?usp=sharing).
It always includes the voice runtime; there is currently **no base-only
variant** on that channel. Build artifact: 6,590,473,855 bytes, SHA-256
`1ac1d9546acd7d745aff02455d1cd2aa7ba952c130b72c59286419efa5dcbd45`.

Then install checkpoints through **Settings → FLUX//NEXUS**: each artifact is
verified against its pinned SHA-256 before it is installed, and a mismatch is
never installed.

## Repository status

This repository contains the FLUXFORM application source: the WinForms shell,
the Python engine layer, the audited DOT + FLUXREFINE RC3 vendor source, the
VOXTRIX native/worker source, packaging and the validation harness. The
restoration provider seam and the separately classified RetinaFace implementation
are present; the permission-restricted GPEN restoration glue/model implementation
is intentionally absent from the public core.

**What is intentionally not here:** model checkpoints, the embedded
Python/CUDA runtime, and the permission-restricted GPEN restoration implementation
are *not* committed. Several upstream checkpoints carry
non-commercial or unresolved redistribution terms (see
[docs/DEPENDENCY-ELIGIBILITY.md](docs/DEPENDENCY-ELIGIBILITY.md)). FLUXFORM
verifies every checkpoint by SHA-256 at startup, so supplying your own
lawfully acquired weights is a first-class workflow — see
[docs/GETTING-MODELS.md](docs/GETTING-MODELS.md).

### Public-core restoration status

The public core is modular and honest about restoration: it can be imported,
inspected, validated and extended without GPEN, but it cannot execute the
legacy restoration stage because that implementation has no upstream license
grant. Full transformation therefore remains a private-full-build capability
until a replacement restoration provider is rights-, quality- and latency-qualified.
The dependency center distinguishes core visual checkpoints, restoration artifacts,
and restoration implementation absence instead of treating them as one opaque
model problem.

<img src="docs/screenshots/dependency-center-public-core.png" alt="FLUX//NEXUS dependency center in a source-only build" width="330" align="right" />

The FLUX//NEXUS dependency center (right, captured from a source-only build
with nothing installed) is where user-acquired checkpoints are imported; each
is verified against its pinned SHA-256 before installation and a mismatch is
never installed.

FLUX//TEMPO, the performance intelligence surface, reports only measured
values — missing runtime data is shown as unavailable rather than manufactured.
([Example capture](docs/screenshots/tempo-fixture.png) — populated with the
harness's *labelled validation fixture* to document the layout; the numbers in
it are not measurements.)

## Requirements

- Windows x64
- A user-writable folder for the portable tree
- A compatible physical camera for normal capture
- A CUDA-capable NVIDIA GPU for the real-time transformation pipeline
- A virtual audio cable (or equivalent receiver route) when sending converted
  voice to applications such as Discord; the Voice workspace warns when input
  and output are the same device
- For development: .NET Framework 4.x `csc.exe` (inbox on Windows),
  Python 3.10+ for tooling, Rust for the VOXTRIX native host

## Build the shell

```powershell
powershell -ExecutionPolicy Bypass -File ./Build.ps1
```

Produces `dist/HEARTLINK/FLUXFORM/` — the GUI executable plus the engine
scripts. The full portable build (embedded runtime + vendor payload) is
covered in [BUILDING.md](BUILDING.md).

## Validation

FLUXFORM is developed harness-first. Deterministic in-process GUI audits
(`--authoring-test`, `--visual-audit`, `--spectrix-audit`, `--resonance-test`)
cover the authoring state machine, layout, anatomy mapping and acoustic
contract without a camera, engine or GPU. Replay-driven harnesses
(`--studio-tour`, `--identity-transition-test`, `--beta-test`) exercise the
real window and pipeline on procedural fixtures, and the verifiers under
`tests/` pin the shared-memory protocol, dependency mirrors, artifact rights,
restoration boundary and publication integrity. A public-core candidate must
pass the checkpoint-free degradation proof in addition to the structural
matrix.

[.github/workflows/ci.yml](.github/workflows/ci.yml) builds the shell and runs
the deterministic checks plus a publication-boundary self-check on every push.
[.github/workflows/release-qualification.yml](.github/workflows/release-qualification.yml)
runs the GPU-dependent candidate matrix on an authorized self-hosted Windows +
NVIDIA runner and uploads evidence — it never publishes; promotion remains a
human decision after the release gate and license scan.

## Documentation

| Document | Contents |
|---|---|
| [docs/README.md](docs/README.md) | Documentation index |
| [docs/TUTORIAL-First-Transformation.md](docs/TUTORIAL-First-Transformation.md) | First-run walkthrough |
| [BUILDING.md](BUILDING.md) | Reproducible build + release-candidate pipeline |
| [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) | Distribution architecture, releases, multipart assets |
| [docs/GETTING-MODELS.md](docs/GETTING-MODELS.md) | Lawful checkpoint acquisition + hash-verified import |
| [docs/DEPENDENCY-ELIGIBILITY.md](docs/DEPENDENCY-ELIGIBILITY.md) | Per-artifact license/eligibility matrix |
| [FLUXIDENTITY.md](FLUXIDENTITY.md) | Identity document schema (v1–v3) |
| [docs/SPECTRIX.md](docs/SPECTRIX.md) | Anatomical awareness surface |
| [docs/HYBRATRIX-DESIGN.md](docs/HYBRATRIX-DESIGN.md) | Software lighting design |
| [docs/COSMETRIX-Implementation.md](docs/COSMETRIX-Implementation.md) | Cosmetic compositor internals |
| [docs/HEARTLINK-Validation.md](docs/HEARTLINK-Validation.md) | Engine bridge validation |
| [docs/screenshots/README.md](docs/screenshots/README.md) | Capture provenance + regeneration |
| [docs/voxtrix/](docs/voxtrix/) | VOXTRIX acoustic contract, ADRs + license audit |
| [docs/perf/](docs/perf/) | NULLTRIX performance campaign reports |
| [docs/sanctum/](docs/sanctum/) | Provenance, rights and publication-boundary records |
| [docs/commercialix/](docs/commercialix/) · [docs/reports/](docs/reports/) | Full audit history (SBOM, matrix, benchmarks, session reports) |
| [docs/GITHUB-SETUP.md](docs/GITHUB-SETUP.md) | Repository upload and release procedure |

## Privacy & responsible use

- All processing is local. No frame, identity, voice sample or setting is
  transmitted anywhere.
- The output surface exposes verified transformed frames, black, or a
  deliberately blurred derivative of the previous transformation during a
  face/identity transition. Additional behaviors are explicit operator
  boundaries rather than hidden fallbacks: the Live Camera tracking-loss policy,
  the Ctrl+B manual comparison mode, and the armed split comparison, which
  mirrors raw input into the clean output only while the operator keeps it
  armed and visibly warned. Outside those deliberate states, faults, staleness
  and generation mismatches fail closed to black.
- Voice conversion fails closed the same way: a failed chain outputs silence
  rather than raw microphone passthrough, and the raw program bypass cannot be
  enabled.
- Use only imagery and voices you own or have documented consent to use.
  Disclose transformed/synthetic media where required by law or platform
  rules. See [SECURITY.md](SECURITY.md) and
  [docs/RESPONSIBLE-USE.md](docs/RESPONSIBLE-USE.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Issues and pull requests are welcome
on the eligible source; please do not submit model weights, personal
references or machine-local configuration.

## License

FLUXFORM application source is licensed under **Apache-2.0**
([LICENSE](LICENSE)). Vendored components retain their own licenses —
see [NOTICE](NOTICE) and [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES).
Model checkpoints and runtime binaries are not licensed by this repository
and remain subject to their upstream terms.

CORRUPTURE and the FLUXFORM logo are trademarks of the project owner.

---

<p align="center"><sub>FLUXFORM — created and maintained by Deffy Pyah Urz · CORRUPTURE Edition</sub></p>
