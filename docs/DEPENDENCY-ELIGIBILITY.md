# FLUXFORM Dependency Eligibility Matrix

Per-artifact eligibility record for publication and distribution decisions.
Tied to exact artifact identities (SHA-256) — not project names. This is an
engineering provenance record, not legal advice. Supersedes the
`replacement-required` shorthand in `docs/commercialix/` with the
publication-oriented disposition used by this repository.

Legend:

- **eligible** — verified redistributable under stated obligations.
- **eligible-with-obligations** — redistributable when attribution/notice
  obligations are honored.
- **user-acquired** — may be lawfully obtained and imported by the user;
  FLUXFORM verifies the exact artifact by hash. Not distributed by us.
- **blocked** — do not distribute until rights are obtained or the
  component is replaced.
- **unverified** — unresolved; treated as blocked until proven otherwise.

## Model checkpoints — visual pipeline (`vendor/dot/saved_models/`)

| Artifact | SHA-256 (pinned in `engine/portable_runtime.py`) | Public terms | Classification | Disposition |
|---|---|---|---|---|
| `simswap/arcface_model/arcface_checkpoint.tar` (SimSwap ArcFace identity, 209,280,521 B) | `52ea5ce4…c7a20` | InsightFace/ArcFace-style public model terms are research/non-commercial; exact artifact provenance unresolved | **user-acquired** | Never shipped. Import path documented in GETTING-MODELS. |
| `simswap/checkpoints/people/latest_net_G.pth` (SimSwap 224 generator, 220,243,703 B) | `24caf144…2330` | CC-BY-NC 4.0 public notice; non-commercial + attribution | **user-acquired** | Never shipped. NC terms permit a user to obtain it for non-commercial local use; we do not redistribute. |
| `simswap/parsing_model/checkpoint/79999_iter.pth` (BiSeNet parsing, 53,289,463 B) | `468e13ca…6567` | MIT implementation claims exist; training-data/downstream terms uncertain | **user-acquired / unverified** | Never shipped pending clarification. |
| `gpen/weights/GPEN-BFR-256.pth` (restoration, 75,573,183 B) | `56ba6ed9…ddc5` | Academic/non-commercial notices; exact redistribution grant unresolved | **user-acquired** | Never shipped. |
| `gpen/weights/RetinaFace-R50.pth` (detector, 109,497,761 B) | `6d1de9c9…a16d` | InsightFace public model terms research/non-commercial | **user-acquired** | Never shipped. |

Notes:

- Non-commercial licensing (CC-BY-NC) restricts *commercial* use. A private
  individual obtaining these weights for local, non-commercial FLUXFORM use
  is the intended workflow — redistribution by this project remains barred.
- These artifacts are required only for the real-time visual pipeline.
  The GUI shell, engine sources and COSMETRIX deterministic renderer are
  fully functional without them for development purposes.

## Model assets — VOXTRIX (`voxtrix/worker/rvc_core/assets/`)

| Artifact | SHA-256 (pinned in `assets/ASSET_MANIFEST.json`) | Public terms | Classification | Disposition |
|---|---|---|---|---|
| `hubert_base/pytorch_model.bin` (189,206,711 B) | `cc8c20f4…2ef5` | ContentVec-500, tensor-identical to upstream `checkpoint_best_legacy_500.pt`; upstream project license MIT | **eligible-with-obligations** | MIT attribution required; owner release-license sign-off still required. |
| `rmvpe/rmvpe.pt` (181,184,272 B) | `6d62215f…c193` | RVC upstream mirror artifact; implementation Apache-2.0 but weight redistribution is not asserted | **user-acquired** | Never shipped or source-exported. `model_assets.py`/`GET-VOXTRIX-MODELS.cmd` downloads only on explicit user action from the pinned upstream URL and verifies byte count + SHA-256 before use. |
| `voxtrix/voices/deffy/deffy.pth` (57,577,722 B) + `deffy.index` (352,278,219 B) | `c8db495c…38f3` / `9acfeadd…6397` | Owner-created starter voice; owner has granted redistribution permission | **release input / owner-attested** | May be copied into the VOXTRIX add-on payload; remains excluded from source export. Record owner attestation before public redistribution. |
| User voice models (`model.pth` + Faiss `.index`) | user-specific | Rights belong to model authors | **user data** | Treated as private local user data; never bundled, referenced by path only. |

## Vendored source code

| Component | License | Classification | Disposition |
|---|---|---|---|
| DOT framework snapshot (`vendor/dot/src`, `configs`, `scripts`) | BSD 3-Clause (Sensity B.V.), `vendor/dot/LICENSE` | **eligible-with-obligations** | Shipped in-repo; license retained. |
| FLUXREFINE RC3 overlay (`vendor/fluxrefine/rc3`) | FLUXFORM first-party | **eligible** | Shipped in-repo; hash manifests retained. |
| RVC upstream extraction (`voxtrix/worker/rvc_core` code) | MIT (`RVC_UPSTREAM_LICENSE`) | **eligible-with-obligations** | Shipped in-repo minus `assets/` weights. |
| RMVPE implementation (`infer/rmvpe.py` lineage) | Apache-2.0 (`RMVPE_APACHE_LICENSE`, Dream-High/RMVPE) | **eligible-with-obligations** | Shipped in-repo; modification marker retained. The `rmvpe.pt` weight remains user-acquired and is not shipped. |
| RVCRealtimeVST worker reference (`rvc_worker.py` lineage) | MIT (`RVC_REALTIME_VST_LICENSE.txt`) | **eligible-with-obligations** | Shipped. |
| Opus vendored source (`voxtrix/native/vendor/opus`) | BSD 3-Clause (Xiph.Org) | **eligible-with-obligations** | Shipped. |
| praat-parselmouth | GPLv3 | **excluded** | Removed from `infer/rtrvc.py` F0 path; must never enter a shipped runtime. CI asserts absence. |
| libsndfile (inside `soundfile` wheel) | LGPL-2.1 | **eligible-with-obligations** | Dynamic linking only; notices + relinkability preserved in packaging. |

## UI typography assets

| Artifact | SHA-256 | Public/provenance terms | Classification | Disposition |
|---|---|---|---|---|
| `src/Resources/creature.ttf` (`creature-display-font`, Creature Display regular, 3,511,900 B) | `e9703803…fdbb` | Maintainer-attested secured rights; embedded artifact metadata cites personal-use terms and requires `Prototype.txt` with redistribution | **eligible-with-obligations** | Bundled in the GUI and copied to `assets/fonts/`; exact `Prototype.txt` notice must ship beside it. |

## Runtime dependencies (portable distribution layer)

| Component | License / terms | Classification | Disposition |
|---|---|---|---|
| Python 3.8/3.12 runtime trees | PSF license family | **eligible-with-obligations** | Redistributable with license retained (`LICENSE_PYTHON.txt`). |
| PyTorch/TorchVision (cu118/cu128 wheels), NumPy, SciPy, scikit-image, Numba, llvmlite, OpenCV, Pillow, Kornia, PyYAML, protobuf, flatbuffers, matplotlib, sounddevice, librosa, faiss-cpu, transformers, soundfile, torchfcpe | MIT / BSD / Apache-2.0 / ISC / HPND / MPL-2.0 per package — exact metadata in `docs/commercialix/COMMERCIALIX_LICENSE_MATRIX.md` + `COMMERCIALIX_SBOM.json` | **eligible-with-obligations** | Redistributable; per-package notices preserved in `*.dist-info`. |
| MediaPipe + `.tflite` assets | Apache-2.0 (code + documented face model cards) | **eligible-with-obligations** | Redistributable with notices/model cards. |
| CUDA/cuDNN binaries via PyTorch wheels | NVIDIA redistributable-library terms bundled with wheels | **unverified → needs counsel review** | Acceptable for private builds; written NVIDIA terms review required before *public* binary redistribution. |
| tomli, typing_extensions, wheel, zipp (undetected metadata) | actual licenses are MIT/PSF — metadata only missing | **unverified (low risk)** | Verify declared licenses before binary redistribution. |
| .NET Framework / WinForms, Segoe UI | Microsoft Windows component terms | **n/a (system-provided)** | Never bundled. |
| NVIDIA display driver | NVIDIA driver terms | **n/a (system-provided)** | Never bundled; user installs. |

## First-party components

| Component | Classification |
|---|---|
| `src/` WinForms shell, `engine/` worker/transport/compositor, `packaging/`, `tests/`, `profiles/Neutral.json`, `voxtrix/native` (DefReal-extracted crates, `MIT OR Apache-2.0`), `voxtrix/worker` first-party files | **eligible** — owner-controlled, Apache-2.0 |
| `ff-icon.*` brand assets, README screenshots | **eligible** — owner-created; trademark retained |
| `src/Resources/genesis/GENESIS-*.png` (AEON, LYRA, ORION, VESPER portraits) | **eligible** — owner-created original synthetic portraits; no real person's likeness; shipped as application assets and seeding material for first-run identities |
| `tests/generated/art0.png`, `art1.png`, `art1-blemish.png` demo fixtures | **eligible** — locally generated synthetic artwork |

## Bottom line for each layer

| Layer | Public status |
|---|---|
| Source repository (everything in this git tree) | **not uniformly open-source / conditionally publishable** — first-party code is Apache-2.0, but vendored SimSwap/NVIDIA layers are non-commercial restricted and GPEN restoration implementation is excluded as permission-required |
| Portable binary archive (runtime + DOT/RC3, checkpoint-free) | **owner-authorized public preview since v1.0.1 (2026-12-08)** — published at owner risk despite unresolved CUDA counsel review; unsigned; visual checkpoints remain user-acquired and are not inside the archive |
| VOXTRIX add-on archive | **owner-authorized public preview since v1.0.1 (2026-12-08)** — RMVPE is not shipped (user-acquired verified download); the owner-attested deffy starter voice is bundled; ContentVec redistribution was signed off by the owner's publication decision; hardware/end-to-end validation remains incomplete |
| Checkpoints | **user-acquired**, hash-verified, never distributed |


## CONTINUUM current truth (2026-12-06)

The older source-repository clearance row is superseded by the modular-core
boundary. The public export intentionally excludes the permission-required GPEN restoration
glue/model implementation while retaining the separately classified
`vendor/dot/src/dot/gpen/retinaface/` subtree. It remains source-available/non-commercial in posture because SimSwap and
NVIDIA-derived implementation files carry restrictive licenses; it must not be
represented as a fully permissive Apache-2.0 combined work. GPEN restoration
is a private/provider capability, not a public-source component.
