# SANCTUM//PROVENANCE — Component & Artifact Rights Matrix

Evidence-grounded audit of every materially relevant component. Code licenses
are tracked separately from model-weight and training-data restrictions.
This matrix records evidence and remaining uncertainty; it is not legal advice.

Classification scale: **CLEARED** · **CLEARED_WITH_OBLIGATIONS** ·
**USER_ACQUIRED** · **RESTRICTED_USE** · **PERMISSION_REQUIRED** ·
**REPLACEMENT_REQUIRED** · **UNVERIFIED**

---

## 1. First-party components

| Component | Evidence | Classification |
|---|---|---|
| FLUXFORM shell/engine/packaging/tests (`src/`, `engine/`, `voxtrix/` first-party) | owner-controlled | **CLEARED** — owner elects Apache-2.0 |
| FLUXREFINE RC3 overlay (`vendor/fluxrefine/rc3/`) | owner's own upstream project | **CLEARED** — first-party |
| Flux extension modules inside `vendor/dot/src/dot/simswap/` (`fluxcore.py`, `flux_resident.py`, `util/feminize_geometry.py`, `util/crease_smooth.py`, `util/derma.py`, `util/ocular.py`, `util/philtrix.py`, `util/liptrix.py`, `util/limbtrix.py`, `util/neck_track.py`, `util/body_track.py`, `util/trachea.py`, `util/voidplate.py`, `util/fluxcore_roi.py`) | flux-prefixed + subsystem naming, authored in this project | **CLEARED** — first-party modifications layered on DOT |

## 2. DOT framework

| Component | Evidence | Classification |
|---|---|---|
| DOT wrapper framework (Sensity `dot`) | `vendor/dot/LICENSE`: BSD-3-Clause, "Copyright (c) 2022, Sensity B.V." | **CLEARED_WITH_OBLIGATIONS** — retain copyright notice + conditions |

## 3. Visual inference implementations incorporated in the DOT tree

| Component | Evidence | Classification |
|---|---|---|
| SimSwap implementation (neuralchen/SimSwap lineage: `fs_model.py`, `models/fs_model` framework files, `util/util.py`, `util/norm.py`, `util/reverse2original.py`, `option.py` heritage) | Upstream repo root LICENSE is **CC-BY-NC 4.0 International** (verified neuralchen/SimSwap LICENSE). Sharing permitted non-commercially with attribution; NOT OSI-open; any commercial pathway excluded | **RESTRICTED_USE** for code redistribution — publishable only in a clearly non-commercial distribution with attribution; user-acquisition preferred |
| NVIDIA SPADE/pix2pixHD-derived layers — `simswap/models/fs_networks.py`, `fs_networks_512.py` | File headers: "Copyright (C) 2019 NVIDIA Corporation… Licensed under the CC BY-NC-SA 4.0 license" | **RESTRICTED_USE** — share-alike non-commercial; derivatives must carry CC-BY-NC-SA. Files ship unmodified with headers intact |
| pytorch-CycleGAN-and-pix2pix framework heritage (`models/base_model.py`, `models/models.py` framework patterns) | junyanz/pytorch-CycleGAN-and-pix2pix is BSD-licensed upstream; SimSwap adaptation is CC-BY-NC | **RESTRICTED_USE** — as distributed through SimSwap the CC-BY-NC terms govern |
| ArcFace implementation (`models/arcface_models.py`) | insightface iresnet heritage; insightface code is MIT ("The code of InsightFace is released under the MIT License… no limitation for academic and commercial usage") | **CLEARED_WITH_OBLIGATIONS** — MIT attribution |
| BiSeNet face-parsing implementation (`parsing_model/`) | zllrunning/face-parsing.PyTorch LICENSE: **MIT** (verified) | **CLEARED_WITH_OBLIGATIONS** — MIT attribution |
| RetinaFace implementation (`gpen/retinaface/`) | biubug6/Pytorch_Retinaface LICENSE.MIT: **MIT** (verified); vendored copy arrived via yangxy/GPEN adaptation | implementation **CLEARED_WITH_OBLIGATIONS** (MIT); yangxy's modifications UNVERIFIED (see GPEN row) |
| GPEN implementation (`gpen/` — `face_enhancement.py`, `face_model/`, `align_faces.py`) | yangxy/GPEN repository **has no LICENSE file** (verified 2026-12: root listing contains no LICENSE). Headers "@author: yangxy (yangtao9009@gmail.com)"; `align_faces.py` "@author: zhaoy, Modified by yangxy". No license = all rights reserved: redistribution is not granted | **PERMISSION_REQUIRED** — cannot be lawfully redistributed in public artifacts; restoration glue/model files are **excluded from publication** while the separately classified RetinaFace subtree is retained (see DISTRIBUTION_ARCHITECTURE). No successor backend is preselected; GFPGAN itself carries restrictive upstream exceptions and requires rights review |
| MediaPipe wrapper (`simswap/mediapipe/`) | Google MediaPipe is Apache-2.0; wrapper uses upstream `mediapipe` package types | **CLEARED_WITH_OBLIGATIONS** — verify file-level authorship before final publish; Apache-2.0 attribution |

## 4. Visual model checkpoints (never bundled in public artifacts)

| Artifact | SHA-256 (pinned) | Evidence | Classification |
|---|---|---|---|
| SimSwap 224 generator `latest_net_G.pth` | `24caf144…` | neuralchen/SimSwap CC-BY-NC 4.0 covers repo content incl. checkpoints | **USER_ACQUIRED** — non-commercial use only; obtain from upstream SimSwap release channels; attribution required |
| ArcFace identity `arcface_checkpoint.tar` | `52ea5ce4…` | insightface policy: pretrained models "available for non-commercial research purposes only"; commercial licensing via contact@insightface.ai | **USER_ACQUIRED** — non-commercial; commercial path exists via InsightFace licensing |
| RetinaFace-R50 detector | `6d1de9c9…` | implementation MIT; weights trained on WIDER FACE (CC BY-NC-ND dataset); no affirmative weight redistribution grant | **USER_ACQUIRED / PERMISSION_REQUIRED** — unverified grant; treat as user-acquired for non-commercial use |
| GPEN-BFR-256 restoration | `56ba6ed9…` | yangxy: models downloadable but "not our best model due to commercial issues"; no license file | **PERMISSION_REQUIRED** — user-acquired; no redistribution grant; GFPGAN migration path recommended |
| BiSeNet parsing `79999_iter.pth` | `468e13ca…` (exact match with upstream distribution) | implementation MIT; weights trained on CelebAMask-HQ (non-commercial research dataset); upstream redistribution question unanswered (issue #47, exact artifact) | **USER_ACQUIRED** — non-commercial; note: **not required at runtime** (`use_mask=False` in all FLUXFORM configs — BiSeNet is never constructed) |
| torchvision ResNet18 backbone `resnet18-5c106cde.pth` | (not pinned — absent from validated tree) | loaded only inside `Resnet18.init_weight`, reachable only when `use_mask=True`; ImageNet-derived weights (research terms) | **USER_ACQUIRED** — optional, inactive in current configuration |

## 5. VOXTRIX audio components

| Component/artifact | Evidence | Classification |
|---|---|---|
| RVC inference code extraction (`voxtrix/worker/rvc_core/`) | RVC-Project MIT (previously audited; GPLv3 praat-parselmouth already removed; `torch.load(weights_only=True)` hardening applied) | **CLEARED_WITH_OBLIGATIONS** — MIT attribution; ship `RVC_UPSTREAM_LICENSE` |
| ContentVec-500class "hubert_base" weights `pytorch_model.bin` | **Lineage corrected this audit**: RVC-Boss confirmed RVC's `hubert_base` is ContentVec 500-class (issue #2121), not Facebook HuBERT. ContentVec repo LICENSE: **MIT** (auspicious3000/contentvec, verified); pretrained models redistributable per MIT (mirror `innnky/contentvec` redistributes "per the MIT license"). Training data lineage (LibriSpeech-derived) permissive | **CLEARED_WITH_OBLIGATIONS** — MIT attribution. **Upgrade from LIBERATION's UNRESOLVED** — see ARTIFACT_RIGHTS.json for remaining verification step (byte-identify vendored file vs upstream checkpoint) |
| RMVPE implementation (`infer/rmvpe.py` lineage) | Dream-High/RMVPE code Apache-2.0; vendored file carries a FLUXFORM modification marker; RVC integration code is MIT | **CLEARED_WITH_OBLIGATIONS** — ship `RMVPE_APACHE_LICENSE` and preserve attribution |
| RMVPE weights `rmvpe.pt` | pinned upstream artifact at `lj1995/VoiceConversionWebUI` HF mirror, byte identity `6d62215f…c193` | **USER_ACQUIRED / NOT_SHIPPED** — source and add-on payloads exclude the weight; `model_assets.py` performs explicit user-initiated download from the immutable pinned URL and verifies byte count + SHA-256 |
| Facebook HuBERT-base (`facebook/hubert-base-ls960`) | HF model card `license: apache-2.0` (not the artifact RVC uses; documented for replacement option) | reference only |
| `voxtrix/voices/deffy/deffy.pth` + `deffy.index` | owner-created starter-voice payload; pinned SHA-256 `c8db495c…38f3` / `9acfeadd…6397`; owner redistribution permission recorded 2026-12-08 | **OWNER_ATTESTED / CLEARED_WITH_OBLIGATIONS** — sole bundled voice, source-export excluded; may ship only in the VOXTRIX add-on with the recorded owner grant |
| User RVC `.pth`/`.index` | user-supplied | **USER_ACQUIRED** — never shipped |

## 6. Runtimes

| Component | Evidence | Classification |
|---|---|---|
| Python 3.8.20 runtime | PSF license | **CLEARED_WITH_OBLIGATIONS** |
| PyTorch/NumPy/OpenCV/MediaPipe etc. wheels | per-package permissive licenses in dist-info | **CLEARED_WITH_OBLIGATIONS** — acquisition from PyPI/download.pytorch.org at install time avoids all archive-redistribution questions (NEXUS provisioning path) |
| CUDA/cuDNN binaries inside torch wheels | NVIDIA EULA — redistribution of extracted copies outside pip workflow unverified | **UNVERIFIED for bundling; CLEARED for user-side pip provisioning** — pip installation from authoritative indexes is the intended upstream distribution mechanism |
| libsndfile (libsndfile-1 via soundfile) | LGPL-2.1 dynamic | **CLEARED_WITH_OBLIGATIONS** — dynamic linking + notice + relinkability |
| opus (voxtrix native vendored) | BSD-3 | **CLEARED_WITH_OBLIGATIONS** |

## 7. Evidence register (primary sources)

1. neuralchen/SimSwap `LICENSE` — CC-BY-NC 4.0 International (repo root).
2. `fs_networks.py`/`fs_networks_512.py` headers — NVIDIA CC BY-NC-SA 4.0.
3. yangxy/GPEN repository root listing — no LICENSE file; README "not our best model due to commercial issues"; GPEN-BFR-2048 withdrawn "due to commercial issues".
4. biubug6/Pytorch_Retinaface `LICENSE.MIT` — MIT.
5. zllrunning/face-parsing.PyTorch `LICENSE` — MIT; issue #47 CelebAMask-HQ non-commercial data lineage; exact artifact hash queried upstream without answer.
6. deepinsight/insightface README/model-zoo — code MIT; pretrained models non-commercial research only; commercial licensing contacts.
7. pytorch/fairseq + HF `facebook/hubert-base-ls960` — Apache-2.0.
8. auspicious3000/contentvec `LICENSE` — MIT; RVC issue #2121 — RVC-Boss: "it's contentvec's 500class model".
9. Dream-High/RMVPE — Apache-2.0; `lj1995/VoiceConversionWebUI` HF mirror MIT metadata.
10. vendor/dot/LICENSE — BSD-3-Clause, Sensity B.V. 2022.

## 8. Remaining uncertainty (register)

- Whether CC-BY-NC redistribution of SimSwap implementation files inside a
  free, non-commercial open-source-adjacent repo is acceptable to upstream —
  no affirmative statement exists; the license text governs. Conservative
  disposition: user-acquire the implementation; FLUXFORM never hosts it.
- GPEN implementation+weights: written permission required for any
  redistribution; no channel currently open (owner decision whether to
  contact yangxy).
- RetinaFace-R50 weight-level grant — unverified.
- Byte-identification of vendored ContentVec/RMVPE weights vs upstream
  artifacts — verification step defined in ARTIFACT_RIGHTS.json (hash
  comparison against authoritative downloads).
- NVIDIA CC-BY-NC-SA interactions with file-level derivatives — counsel
  question if modifications to those files are ever needed (currently none).
