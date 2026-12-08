# Obtaining FLUXFORM model checkpoints

FLUXFORM does not distribute visual-pipeline checkpoints or the RMVPE pitch
weight. Several upstream artifacts carry non-commercial or unresolved
redistribution terms, so the supported workflow is: **you lawfully acquire the
exact artifacts, drop them into the expected folders, and FLUXFORM verifies
them by SHA-256 before anything runs.** Wrong or tampered files are refused
with an actionable error. The optional VOXTRIX add-on may separately bundle the
owner-attested `deffy` starter voice and ContentVec once its release sign-off is
recorded.

> You are responsible for complying with each upstream license — several
> checkpoints are non-commercial research artifacts. Review
> [DEPENDENCY-ELIGIBILITY.md](DEPENDENCY-ELIGIBILITY.md) first.


## SANCTUM update — FLUX//NEXUS dependency center

The application now ships a dependency center (Settings → FLUX//NEXUS) that lists
every required and optional artifact with its license position, verifies SHA-256
during import, and installs atomically. Importing through the app is the
supported path; manual placement still works when bytes match the pins exactly.

License-position corrections established by the SANCTUM provenance audit
(docs/sanctum/PROVENANCE_MATRIX.md):

- The BiSeNet parsing checkpoint and the torchvision ResNet18 backbone are
  **optional and inactive**: every shipped configuration runs `use_mask=false`,
  so neither file is ever loaded at runtime. Skip them unless you are doing
  research with modified configurations.
- VOXTRIX's `hubert_base` weights are actually **ContentVec 500-class** (MIT),
  not Facebook HuBERT — redistribution position is far stronger than previously
  recorded. ContentVec tensor identity is proven; MIT attribution and owner
  release sign-off are required.
- The RMVPE implementation is Apache-2.0 (Dream-High/RMVPE) and the vendored
  inference glue is MIT (RVC-Project). The `rmvpe.pt` weight is **not bundled
  or source-exported**. The supported path is an explicit user-initiated fetch
  from the pinned RVC upstream mirror, followed by byte/SHA-256 verification
  before load.
- GPEN carries **no license** upstream; acquisition is personal-use-only and
  FLUXFORM can never bundle it. The GFPGAN migration roadmap lives in
  `docs/sanctum/BACKEND_INDEPENDENCE_ROADMAP.md`.

## Visual pipeline checkpoints

Place these under `vendor/dot/saved_models/` (a development checkout) or the
equivalent path inside a portable tree:

| Expected path | SHA-256 | Upstream project |
|---|---|---|
| `simswap/arcface_model/arcface_checkpoint.tar` | `52ea5ce4902017b77a2bb811dd9a82f57dee3883e06c18a42d288437263c7a20` | SimSwap / InsightFace ArcFace |
| `simswap/checkpoints/people/latest_net_G.pth` | `24caf144e9aabd5acd1127b06f13ed3528240adb9e747d77a94ac3f33e672330` | SimSwap 224 generator |
| `simswap/parsing_model/checkpoint/79999_iter.pth` | `468e13ca13a9b43cc0881a9f99083a430e9c0a38abd935431d1c28ee94b26567` | BiSeNet face parsing (SimSwap bundle) |
| `gpen/weights/GPEN-BFR-256.pth` | `56ba6ed9d19e1e1c2ec36bc63e1ef9d54ed1bc544b4f8f0769222660d255ddc5` | GPEN face restoration |
| `gpen/weights/RetinaFace-R50.pth` | `6d1de9c2944f2ccddca5f5e010ea5ae64a39845a86311af6fdf30841b0a5a16d` | RetinaFace detector (InsightFace bundle) |

Authoritative sources: the public project pages for SimSwap
(neuralchen/SimSwap), InsightFace (deepinsight/insightface) and GPEN
(yangxy/GPEN). Follow each project's own published download links — do not
use re-uploaded mirrors, which break both provenance and the hash pins.

Verify before use:

```powershell
py -3.12 -B -c "import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],'rb').read()).hexdigest())" path\to\file.pth
```

If the hash doesn't match, FLUXFORM will refuse it — get the exact revision.

## VOXTRIX assets

Place these under `voxtrix/worker/rvc_core/assets/`:

| Expected path | SHA-256 | Role |
|---|---|---|
| `hubert_base/pytorch_model.bin` | `cc8c20f4b90a520757260197a3ff2505705a7adbd20ad9eeaa4e1a9b38442ef5` | HuBERT/ContentVec feature extractor |
| `rmvpe/rmvpe.pt` | `6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193` | RMVPE pitch extractor — user-acquired cache |

`rmvpe.pt` must not be committed or bundled. In a packaged VOXTRIX add-on,
run `voxtrix\GET-VOXTRIX-MODELS.cmd`. In a development checkout, run:

```powershell
runtime\python.exe voxtrix\worker\model_assets.py --assets-root voxtrix\worker\rvc_core\assets --download-rmvpe
```

The helper downloads the pinned RVC upstream artifact:

```text
https://huggingface.co/lj1995/VoiceConversionWebUI/resolve/59fba2c8198440c5efa520db869023ca8b12a815/rmvpe.pt
```

It verifies **181,184,272 bytes** and the SHA-256 above before atomically
installing the file. Manual placement remains supported if the file already
matches the pin exactly; mismatched files are refused.

Plus the small companion configs (`config.json`,
`preprocessor_config.json`) from the same source.

## User voice models (VOXTRIX)

RVC voice checkpoints (`*.pth` + optional Faiss `*.index`) are **your
data**. Keep them anywhere local and point FLUXFORM's voice workspace at
them. They are referenced by path, never copied, embedded or uploaded.
The optional VOXTRIX add-on separately ships the `voxtrix/voices/deffy`
starter voice, selected only when no user model is configured.
Only use voice models you are authorized to use; see
[SECURITY.md](../SECURITY.md) for the untrusted-model loading boundary.

## Embedded Python/CUDA runtime (portable builds)

The portable tree expects a Python 3.8 x64 environment with the CUDA-enabled
PyTorch dependency set (torch 2.0.1+cu118 era — exact package inventory in
`docs/commercialix/COMMERCIALIX_SBOM.json`). Configure its location in
`packaging/portable-build.config.json`; the build verifies and copies it.
The NVIDIA display driver is system-provided and is never bundled.
