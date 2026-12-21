# Repository screenshots

## README gallery · December 21, 2026

The six rc1 images are unedited Windows captures from FLUXFORM 2.0.0-rc.1. Both capture runs used the same executable (SHA-256 `83229198E4239F08A93B61F96E167376408A537A345592B3A2E65576793291A9`) with isolated identity state. The illustrated build is private. These images document its interface and do not establish public feature availability or camera performance.

| File | Capture |
| --- | --- |
| rc1-studio.png | `--studio-tour` frame `06-live-transforming.png`. The private GPU pipeline applied GENESIS-LYRA to replay input GENESIS-VESPER using the two portraits in `src/Resources/genesis`. The displayed rates are replay measurements. |
| rc1-identities.png | `--visual-audit` · `identities.png` · four bundled portraits |
| rc1-refinement.png | `--visual-audit` · `edit-refinement-eyes.png` · offline anatomy view |
| rc1-output.png | `--visual-audit` · `settings-clean-output.png` · policy controls |
| rc1-voice.png | `--visual-audit` · `voice.png` · idle, without a pitch model |

For the offline views, run `--visual-audit <out-dir> 1440x860` with an isolated state directory and the test fixture directory configured. For Studio, use the tour arguments below with the two portrait files as source and target. No live camera or microphone input was used.

## Installer gallery

The guided setup also uses rc1-render.png from the same offline audit (render-studio.png). It shows an empty queue. The installers offer Render Studio as a separate download, selected by default.

## Archived 1.0.0 gallery

Curated captures of FLUXFORM PORTAL **1.0.0**, taken on 2026-12-06 from the
executable built from this source (`Build.ps1` → `dist/HEARTLINK/FLUXFORM/FLUXFORM.exe`).
Nothing here is a mock-up or a retouched render; every image is a `PrintWindow`
capture of the real application window produced by one of the repository's own
validation harnesses. No personal identity, voice model, camera image, file
path or credential appears in any capture.

There are two kinds of capture, and they are labelled for what they are.

| Provenance | Meaning |
|---|---|
| **Live pipeline** (`--studio-tour`) | The real inference pipeline running on an NVIDIA GPU, fed by the *procedural replay fixtures* `tests/generated/art0.png` / `art1.png` (drawn by `tests/generate_replay.py`; no human photograph is involved). The transformation is real, but its quality on cartoon fixtures is not representative of photographic input, and the throughput figures in the status bar come from replay input, not a camera. |
| **Deterministic audit** (`--visual-audit`) | The real UI composed offline without a camera or engine session. Identity state is redirected to a temporary harness tree, so the wardrobe shows only the shipped FLUX//GENESIS portraits. |

| File | Surface | Provenance |
|---|---|---|
| `studio-live-transform.png` | Studio, verified transformed preview | Live pipeline (replay fixture) |
| `studio-split-comparison.png` | Split raw/transformed comparison | Live pipeline (replay fixture) |
| `clean-output-window.png` | Clean output window used by OBS | Live pipeline (replay fixture) |
| `studio-ready.png` | Studio, ready to start, GENESIS identity | Deterministic audit |
| `studio-first-run.png` | Studio first run, no camera selected | Deterministic audit |
| `identities-genesis.png` | Identity wardrobe with the four GENESIS portraits | Deterministic audit |
| `refinement-spectrix.png` | Edit look › Refinement with FLUX//SPECTRIX anatomy | Deterministic audit |
| `makeup-cosmetrix.png` | Edit look › Makeup (COSMETRIX) customize | Deterministic audit |
| `hybratrix-lighting.png` | Edit look › HYBRATRIX, Warm Studio treatment | Deterministic audit |
| `voxtrix-voice-studio.png` | VOXTRIX voice studio, no model loaded | Deterministic audit |
| `tempo-fixture.png` | Settings › Performance, FLUX//TEMPO analysis | Deterministic audit, **populated with a labelled validation fixture**. These are not measurements. |
| `settings-clean-output.png` | Settings › Clean output policy | Deterministic audit |
| `command-palette.png` | Ctrl+K command palette, filtered | Deterministic audit |
| `dependency-center-public-core.png` | FLUX//NEXUS dependency center (cropped) | Deterministic audit run from a source-only build with no runtime or checkpoints, which shows what a public-core user sees |

To regenerate, run the harness commands in `AGENTS.md` (`--visual-audit <dir> 1600x1000`
with `FLUXFORM_FIXTURE_DIR` pointing at `tests/generated`, and `--studio-tour`),
then copy the selected files here. Only add a capture after checking it for
personal paths, identities, device names and unrelated windows.
