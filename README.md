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
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%20x64-1a1d24" />
  <img alt="Runtime" src="https://img.shields.io/badge/engine-Python%203.8%20%2B%20CUDA-1a1d24" />
  <img alt="Shell" src="https://img.shields.io/badge/shell-.NET%20WinForms-1a1d24" />
  <img alt="License" src="https://img.shields.io/badge/license-Apache--2.0%20(source)-1a1d24" />
</p>

---

FLUXFORM is a local-first, real-time identity studio. It captures a camera,
transforms the live image with locally installed inference models, lets you
refine geometry, restoration, eyes, lips, skin, color and COSMETRIX makeup,
converts voice locally through the optional VOXTRIX runtime, and publishes
clean output surfaces for creative production.

Everything runs on your machine. There is no telemetry, no cloud inference,
no account, no subscription and no paywall.

![FLUXFORM Studio transforming in real time](docs/screenshots/studio-live-transform.png)

*The Studio during a verified live transformation — captured from the real
inference pipeline driven by the repository's procedural replay fixture
(no human photograph involved). See
[docs/screenshots/README.md](docs/screenshots/README.md) for capture provenance.*

## Capabilities

- **Real-time face transformation** — SimSwap-class generation with pinned,
  hash-verified checkpoints and a fail-closed verified-frame pipeline.
- **Facial morphology & refinement** — NEOTRIX geometry, complexion and
  temporal stabilization with live per-parameter control.
- **FLUX//SPECTRIX anatomical awareness** — offline canonical-face inspection
  that shows the anatomical influence of refinement categories and individual
  controls before values are changed; it is never part of live output.
- **COSMETRIX / DERMATRIX** — deterministic cosmetic compositing (makeup,
  ocular, lip, skin work) rendered over final facial geometry without a
  second inference pass.
- **FLUX//IDENTITY** — portable local JSON identities bundling the source
  reference, transformation parameters, makeup state and optional voice
  settings. Identities never leave the machine.
- **FLUX//DIRECTOR** — an eight-cue live performance rail, collapsed by
  default to reclaim preview space, that fires assigned identities through the
  same verified transition and rollback barrier as the wardrobe. Keyboard
  access (Ctrl+Shift+1 through Ctrl+Shift+8) remains live while the rail is
  hidden.
- **VOXTRIX** — optional local voice conversion (RVC-class inference over a
  native Rust control plane) distributed as a separable add-on.
- **Clean output** — a dedicated verified-frame output surface for OBS or
  direct capture. Ctrl+B is an explicit operator-controlled unmodified-camera
  comparison with visible state and provenance; it is never an accidental fallback.
  The output menu can also arm a draggable split raw/transformed comparison;
  while it is armed the clean output mirrors the same split so receivers can
  audit the difference, and the Studio warns the operator until it is disarmed.
- **FLUX//TEMPO** — measured performance intelligence: pipeline cost atlas,
  camera-bound versus processor-bound diagnosis, nested-span honesty and
  reversible one-click tuning guidance. It never changes a look automatically.
- **Portable** — the full application runs from a folder. No global Python,
  Conda, CUDA toolkit, installer or administrator launch required.

| GENESIS identity wardrobe | SPECTRIX anatomical inspection | COSMETRIX makeup |
|---|---|---|
| ![Identity wardrobe with the four GENESIS portraits](docs/screenshots/identities-genesis.png) | ![Refinement with SPECTRIX anatomy](docs/screenshots/refinement-spectrix.png) | ![Makeup customize](docs/screenshots/makeup-cosmetrix.png) |

| Split comparison (live) | HYBRATRIX lighting | VOXTRIX voice studio |
|---|---|---|
| ![Split raw/transformed comparison](docs/screenshots/studio-split-comparison.png) | ![HYBRATRIX warm studio treatment](docs/screenshots/hybratrix-lighting.png) | ![Voice studio](docs/screenshots/voxtrix-voice-studio.png) |

The split-comparison capture is live-pipeline evidence on the procedural
replay fixture; the others are deterministic UI captures of the real
application — see [docs/screenshots/README.md](docs/screenshots/README.md).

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

### Current release — v1.0.1 public preview

Owner-authorized public previews are on
[GitHub Releases](https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/tag/v1.0.1):

- **`FLUXFORM-Portable-Win64.zip`** (multipart) — the checkpoint-free core
  portable tree. **It is not a ready-to-transform deepfake bundle:** visual
  inference checkpoints are user-acquired and the permission-restricted GPEN
  restoration implementation is absent, so the legacy visual transformation
  path refuses to run (fail-closed) in this core — importing checkpoints alone
  cannot enable it.
- **`FLUXFORM-VOXTRIX-Addon-Win64.zip`** (multipart) — the optional voice
  runtime layered onto the base tree, including the owner-attested deffy
  starter voice. `rmvpe.pt` is not bundled; use `GET-VOXTRIX-MODELS.cmd` for
  the pinned, hash-verified download. Hardware/end-to-end validation is
  incomplete.

Both archives are unsigned; verify the published SHA-256 sums. The v1.0.1
activation is an owner risk decision — the CUDA/cuDNN redistribution review
remains unresolved as a counsel matter. See
[docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) for multipart assembly
instructions and the release-gate evidence chain.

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
- A CUDA-capable NVIDIA GPU for the real-time pipeline
- For development: .NET Framework 4.x `csc.exe` (inbox on Windows),
  Python 3.10+ for tooling, Rust for the VOXTRIX native host

## Build the shell

```powershell
powershell -ExecutionPolicy Bypass -File ./Build.ps1
```

Produces `dist/HEARTLINK/FLUXFORM/` — the GUI executable plus the engine
scripts. The full portable build (embedded runtime + vendor payload +
checkpoints) is covered in [BUILDING.md](BUILDING.md).

## Documentation

| Document | Contents |
|---|---|
| [BUILDING.md](BUILDING.md) | Reproducible build + release-candidate pipeline |
| [docs/GETTING-MODELS.md](docs/GETTING-MODELS.md) | Lawful checkpoint acquisition + hash-verified import |
| [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) | Distribution architecture, releases, multipart assets |
| [docs/DEPENDENCY-ELIGIBILITY.md](docs/DEPENDENCY-ELIGIBILITY.md) | Per-artifact license/eligibility matrix |
| [docs/GITHUB-SETUP.md](docs/GITHUB-SETUP.md) | Repository upload and release procedure |
| [docs/TUTORIAL-First-Transformation.md](docs/TUTORIAL-First-Transformation.md) | First-run walkthrough |
| [FLUXIDENTITY.md](FLUXIDENTITY.md) | Identity document schema |
| [docs/voxtrix/](docs/voxtrix/) | VOXTRIX architecture decisions + license audit |
| [docs/commercialix/](docs/commercialix/) | Full dependency audit history (SBOM, matrix, benchmarks) |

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
