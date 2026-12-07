# COMMERCIALIX Audit — FLUXFORM PORTAL 0.3.0-b3

Status: evidence-based working audit, not a release authorization.

## Scoring rubric

Each category is scored 0–100: 90–100 release-grade with minor residual risk; 75–89 usable with documented gaps; 50–74 functional but material productization risk; 25–49 serious distribution risk; 0–24 release-blocking. Scores are diagnostic, not additive permission to release. Licensing, privacy, security and correctness act as gates.

| Category | Initial verified score | Rationale |
|---|---:|---|
| Architecture | 68 | Clear out-of-process engine boundary, robust transport abstraction and isolated clean output; offset by vendor staging complexity, hash-patched execution and legacy compatibility surfaces. |
| Runtime performance | 52 | Real 720p replacement achieves roughly 17–20 transformed FPS on the test GPU, not capture-rate parity; GPEN/deformable postprocessing dominate. |
| Resource efficiency | 28 | 5.66 GiB uncompressed distribution and approximately 4.4–4.5 GiB runtime VRAM in replay validation; large CUDA dependency floor. |
| Stability | 62 | Core heartlink/alpha1/alpha3/ROI/registry tests pass, but the fresh full matrix exposed alpha2/beta failures requiring investigation. |
| Security | 70 | Local-first, hash-pinned sources/models and bounded repair are strong; dynamic staging/exec and old pinned dependencies require hardening and vulnerability review. |
| Privacy | 82 | No raw-frame output packet, black/fail-closed output, local processing and no telemetry; responsible-use/documentation still needs strengthening. |
| Licensing | 15 | Core model checkpoints are non-commercial, research-only or unresolved. This is release-blocking. |
| Portability | 72 | Portable tree works without global Python/Conda; NVIDIA/CUDA and Windows x64 remain hard constraints. |
| Distribution | 24 | 5.66 GiB uncompressed / 3.32 GiB zip baseline; hardcoded build inputs and very large CUDA runtime. |
| User experience | 63 | Polished owner-drawn UI, sensible overlays and diagnostics; first-launch/legal/hardware messaging still incomplete. |
| Maintainability | 58 | Tests and manifests are unusually strong; external hardcoded paths, vendor overlays and generated recovery copies increase maintenance burden. |
| Test coverage | 74 | Broad automated validation exists, including transport, privacy gates, compositing and GUI harnesses; long-running physical-camera and OBS workflows remain externally validated. |

Unweighted diagnostic mean: **54/100**. Release eligibility: **blocked** regardless of mean because the licensing gate fails.

## Verified findings

### F-01 — Commercial redistribution blocker: model rights

Evidence: public upstream notices and bundled source headers identify SimSwap as non-commercial; ArcFace/RetinaFace public model terms are research/non-commercial; GPEN redistribution is academic/unclear. The artifacts are hash-pinned in `engine/portable_runtime.py` and inventories are now in `COMMERCIALIX_SBOM.json` / `COMMERCIALIX_LICENSE_MATRIX.md`.

Severity: critical. Root cause: model weights and some model-adjacent code were selected for research/private use, not cleared for commercial redistribution. Affected components: `vendor/dot/saved_models/simswap/*`, `vendor/dot/saved_models/gpen/weights/*`.

Remediation: obtain written commercial licenses or replace/retrain the identity, generation, parsing, detection and restoration stack under commercial-compatible terms. Effort: very high. Benefit: removes the primary legal gate. Regression risk: high if replacement changes visual quality. Validation: counsel-reviewed license matrix plus visual/performance parity suite.

### F-02 — Oversized embedded runtime

Evidence: `dist/PORTABLE/FLUXFORM` measured 24,878 files / 5,791 MiB; zip measured 3,394 MiB. `torch_cuda.dll`, cuDNN, cuBLAS and solver/FFT/sparse CUDA libraries dominate.

Severity: high for distribution, not correctness. Root cause: full CUDA-enabled PyTorch dependency set plus broad Conda/runtime artifacts. Remediation in progress: explicit evidence-based pruning in `packaging/build_portable.py`. A hardlink-based stripped candidate measured approximately 5,080 MiB after validated pruning candidates, a provisional 711 MiB uncompressed reduction. Validation is incomplete until a rebuilt portable tree passes the full matrix.

### F-03 — DOT import side effects pulled unused engines into production startup

Evidence: `dot.py` imported `faceswap_cv2` and `fomm` unconditionally. This made `dlib` and alternate-engine transitive dependencies mandatory merely to import DOT, even when production uses SimSwap. A staged lazy-import boundary was added in `engine/heartlink.py`; `verify_heartlink` then passed with `dlib`, `face_alignment`, `numba` and `llvmlite` absent from the stripped candidate.

Severity: medium-high. Benefit: smaller runtime, faster/cleaner import graph, reduced dependency surface. Regression risk: alternate DOT engines remain constructible but now import lazily; production SimSwap path is validated, alternate engines are outside the FLUXFORM production path.

### F-04 — Validation matrix is not currently all green

Evidence: fresh baseline matrix: registry, ROI, test, alpha1, alpha3, heartlink GUI and verify_heartlink passed; `verify_shm_protocol` failed only because host Python lacked NumPy; alpha2 exited `-1` without writing its artifact; beta failed at “Diagnostics window disrupted the session.” These are not yet diagnosed as product defects versus harness timing/environment issues.

Severity: high until classified. Validation methodology: rerun isolated alpha2/beta with artifacts, inspect timing and replay windows, fix root cause rather than weakening assertions.

### F-05 — Build inputs are machine-specific

Evidence: `packaging/build_portable.py` defaults to `<DOT-HOME>\miniconda3\envs\dot-clean`, `<DOT-HOME>\dot`, `<DOT-HOME>\saved_models`, and `<PRIVATE-PROJECTS>\FLUXREFINE\phase1\rc3`.

Severity: medium. Benefit of remediation: reproducible build infrastructure. Proposed remediation: require explicit arguments or environment-file configuration, while retaining current defaults only as a local convenience. Effort: low-medium.

### F-06 — Security-sensitive dynamic staging

Evidence: `heartlink.py` copies hash-verified DOT/RC3 source to a temporary directory, rewrites exact camera-boundary text and imports/executes it. Hash pinning is deliberate and effective against accidental/vendor drift, but it remains dynamic code execution.

Severity: medium. Remediation: minimize patched surface, add patch-unit tests, consider producing an immutable pre-staged engine package with signatures. Do not weaken hash verification.

### F-07 — Strong privacy architecture must remain invariant

Evidence: output frames are only exposed after transformation/provenance validation; output clears on errors, stale frames, disconnects, avatar-generation changes and worker death. There is intentionally no raw-frame output packet. Clean output is fed independently of workspace navigation.

Severity: strength to preserve. Any optimization bypassing this invariant is a regression by definition.

## Hypotheses requiring proof

- Additional CUDA DLLs cannot simply be deleted: PE inspection shows many are direct/transitive dependencies of `torch_cuda.dll` and loader failure would occur even if inference rarely uses the corresponding math operation.
- MediaPipe non-face `.tflite` assets may be removable only when their protobuf/module surfaces remain; removing whole module folders breaks import-time references.
- `torch/testing` is not removable despite appearing test-only because `torch.autograd.gradcheck` imports it during normal `torch` initialization.
- `scipy` is currently required by normal `skimage` imports. Removing it requires replacing or isolating the small `SimilarityTransform` usage, then validating numerical parity.

## Current disposition

Technical hardening may continue, but public commercial distribution must not proceed under the current model stack.
