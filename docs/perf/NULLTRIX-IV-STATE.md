# NULLTRIX IV working state

Completed since the NULLTRIX IV directive began:

- Reconciled Generation III reports/artifacts; no benchmark processes were running.
- Implemented VERITAS IV benchmark corrections in `tests/benchmark_parity.py` and `tests/benchmark_nulltrix.py`:
  - monotonic legacy/resident GPEN forward invocation counters;
  - explicit zero-forward validation;
  - camera-only GPEN optional semantics;
  - sequence-tagged processing/offer spans and exact paired render critical path;
  - render-sink sequence recording and unique validated-output FPS;
  - frozen per-series gen3 engine/RC3 variants;
  - initial/final variant hash verification;
  - harness revision hashes;
  - frozen shared DOT baseline for gen3 series (implemented after first smoke; requires fresh smoke).
- Smoke evidence before baseline-freeze edit: `tests/generated/nulltrix4-veritas-smoke.json`; both gen2/gen3 gpen0 rows qualified, zero monotonic forwards, zero unmatched sequence spans, 109/109 and 137/137 unique sink sequences.
- Wrote `docs/perf/NULLTRIX-IV-VERITAS.md`.

Immediate next steps:
1. Freshly smoke test `tests/benchmark_nulltrix.py` after baseline freeze.
2. Expand direct `Bridge.offer()` regression coverage in `tests/verify_heartlink.py`/`verify_nulltrix.py`.
3. Instrument COSMETRIX effect-level costs.
4. Build precise refinement workload matrix.
5. Only then implement the next production optimization.

Do not treat NULLTRIX IV as complete. No release/candidate action has occurred.

Additional baseline-freeze correction: the first post-freeze smoke correctly failed because copying only `src/dot` broke root-relative source manifest verification (`run_omnitrix.bat` missing). The harness was corrected to freeze the complete `vendor/dot` root layout, using hardlinks for large files with copy fallback. This failure must be retained as evidence; a fresh smoke is still required before using the corrected freeze path.


## Production-performance checkpoint — active COSMETRIX

Implemented after the VERITAS hardening addendum:

- Added observability-only COSMETRIX per-effect timing (`confidence_gain`, DERMATRIX/complexion/creative/eye/lip totals, complexion subeffects, reconstruction/protection) plus lifetime/window telemetry and mask-cache hit/miss attribution. `tests/benchmark_nulltrix.py` now aggregates those effect distributions.
- Added mask-cache per-kind hit/miss telemetry. A temporary capacity increase from 24 to 96 entries was evaluated but **not retained**. Moving-sequence qualification (`tests/generated/cosmetrix-motion-capacity.json`) passed protection-alignment and exact-repeat checks, yet capacity-24 and capacity-96 were not byte-identical on 4 frames (maximum channel delta 6) and capacity 96 did not improve hit/miss behavior in that sequence (cap24 155 hits/757 misses; cap96 154 hits/742 misses). Production therefore remains at conservative capacity 24 pending stronger evidence.
- Implemented exact reconstruction/protection optimizations:
  - protection restoration is now folded into the pending reconstructed byte image before the single ROI write, eliminating a full-ROI copy while preserving identical bytes;
  - reconstruction subtraction/addition use exact in-place NumPy output operands rather than extra temporary planes;
  - alpha conversion avoids redundant float32 copies when already float32;
  - `apply_luminance_color` reuses one scratch plane inside its per-channel multiply/add sequence while preserving the same arithmetic order.
- Deterministic controlled byte parity for the advanced COSMETRIX fixture remained exact after these changes: SHA256 `b2037b01ae033ae2be26fc8d9cf369c4d5a5d036831e9b73b1fb6674dec0a089`.
- `tests/verify_cosmetrix.py` passes after the retained optimizations. Advanced-all timing remains noisy under background load, but fastest-iteration evidence moved from 9.38 ms before the optimization sequence to 6.38–7.38 ms in post-optimization runs. Treat this as controlled directional evidence, not final qualification.
- `tests/verify_shm_protocol.py` still passes 61/61 after telemetry exposure changes.

Hardened single-row profile evidence: `tests/generated/nulltrix4-production-profile.json`.

- `gpen70`: 27.78 FPS, processing mean 35.42 ms, paired render critical path 35.49 ms, qualified.
- `refinement_active`: 15.29 FPS, processing mean 64.78 ms, paired render critical path 64.79 ms, qualified. Stage attribution shows `gpen_crop` mean 31.06 ms and `ocular` mean 5.03 ms as the dominant refinement-specific costs; this aggregate is not yet sufficient synchronization attribution because crop-native host/device substage boundaries remain too coarse.
- `makeup_active`: 20.24 FPS, processing mean 34.28 ms, paired render critical path 48.67 ms, qualified. COSMETRIX mean 13.34 ms; dominant effect costs were complexion total 7.41 ms, eyes total 5.48 ms, eyeshadow 1.64 ms per eye, reconstruction 1.60 ms, protection 1.38 ms, blush 1.19 ms, lips total 1.08 ms.
- All rows used validated transformed output only, had clean fail-closed counter evidence, and had no execution-validation failures.

Immediate production next step: instrument `_refine_swapped_crop()` internals with precise crop-native GPEN/postprocess, host mouth/ocular, upload/download and synchronization boundaries before selecting any refinement optimization. Do not treat the single-row active profile as release qualification.

## VERITAS IV midpoint checkpoint — COSMETRIX comparison and refinement attribution

### COSMETRIX repeated matched comparison

Evidence: `tests/generated/nulltrix4-cosmetrix-matched.json`; three matched 8-second `makeup_active` trials each for frozen `gen3-precosmetrix` and frozen current Gen3. All rows qualified with clean fail-closed validation.

Median results:

| variant | transformed FPS | validated-output FPS | processing mean | paired critical path |
|---|---:|---:|---:|---:|
| pre-COSMETRIX optimization | 20.04 | 20.38 | 34.56 ms | 49.52 ms |
| current | 20.42 | 20.88 | 34.25 ms | 48.32 ms |

Per-trial processing p95 remained approximately 38.03–40.34 ms for both variants, so this is a modest improvement with substantial machine variability, not a decisive large gain. COSMETRIX telemetry means were approximately 12.70–12.98 ms current versus 12.96–13.63 ms in the pre variant. The retained exact changes are therefore supported as non-regressing directional improvements, not as final release qualification.

### Refinement synchronization attribution

Evidence: `tests/generated/nulltrix4-refinement-attribution.json`, detailed FLUXSCOPE, qualified. Refinement-active processing mean was 65.33 ms and paired critical path 65.60 ms.

Precise decomposition showed:

- `gpen_resident_download` host wall mean 20.72 ms, but its CUDA copy span was only about 0.41 ms. This is primarily host synchronization waiting for prior CUDA work, not host copy cost.
- CUDA spans included GPEN forward mean 8.72 ms and SimSwap mean 13.54 ms. Device execution/backlog remains the dominant synchronization cause.
- Host suffix mean 7.34 ms, including crease smoothing mean 5.40 ms and host resize mean 1.38 ms.
- Mouth/ocular handoff total mean 16.40 ms, including FaceMesh mean 5.54 ms, ocular mean 5.26 ms, midline geometry mean 2.20 ms, and conversion/upload substages below 1 ms each.
- Composite host wall mean 10.05 ms.

This evidence rules out treating `gpen_resident_download` as a simple memcpy bottleneck. Large pipeline re-ordering or model changes would be required to attack the dominant synchronization term and is not a bounded fidelity-preserving optimization. The selected bounded optimization class is therefore exact arithmetic/temporary elimination in resident tensor conversion and full-frame composite blending.

### RC3 overlay incident retained as evidence

An incorrect local overlay replacement briefly dropped the pre-existing instrumented `reverse2original.py` implementation. The corrected benchmark failed closed with `reverse2wholeimage() got an unexpected keyword argument 'blend_scope'`; evidence is preserved at `tests/generated/nulltrix4-refinement-composite-overlay-failure.json`. The instrumented overlay was restored from frozen series evidence before applying the exact composite arithmetic change. This is benchmark-process evidence and not a production-runtime failure.

### Bounded refinement/composite arithmetic qualification checkpoint

The first bounded refinement optimization retained for evaluation consists only of exact arithmetic/temporary elimination:

- in-place float normalization in host tensor conversion where operation ordering is unchanged;
- in-place resident blend arithmetic, verified byte-exact against the prior formula on deterministic random tensors;
- in-place full-frame composite clamp/blend arithmetic, preserving the original broadcast shape semantics and zero-face behavior.

A focused CUDA oracle verified exact output equality for the rewritten composite blend. Controlled 720p CUDA timing of the isolated blend expression showed median device time improving from approximately 0.325 ms to 0.274 ms, a small theoretical critical-path reduction.

Repeated matched production evidence is in `tests/generated/nulltrix4-refinement-composite-matched.json` (three 8-second refinement-active trials per variant, all qualified, zero execution-validation failures). Medians were effectively neutral within system noise:

| variant | transformed FPS | validated-output FPS | processing mean | paired critical path | composite mean |
|---|---:|---:|---:|---:|---:|
| pre-refinement arithmetic | 15.81 | 16.25 | 62.64 ms | 62.72 ms | 10.06 ms |
| current | 15.72 | 16.13 | 62.92 ms | 62.77 ms | 9.83 ms |

Thus the exact composite change is retained only as a small exact non-regressing arithmetic improvement supported by the focused device oracle; the production matrix does **not** support a claim of meaningful end-to-end refinement speedup. The dominant unoptimized cost remains CUDA execution/backlog synchronization, especially the approximately 20 ms host wait at `gpen_resident_download`. No larger refinement restructuring has been justified as bounded and fidelity-preserving.

## Terminal closeout addendum — owner-directed installation

The final independent qualification chain was not completed. The repeated principal core matrix completed with 48/48 qualified runs, but the broader coverage matrix was stopped at the owner's direction after partial progress. Application-layer final matrices, sustained endurance, VOXTRIX co-load, complete regression/release-gate validation, and independent candidate promotion remain unproven.

The isolated candidate `portable-win64-20261205T212223Z` was nevertheless synchronized into the owner's live `RELEASE/` installation at the owner's explicit direction after they chose to skip further validation. Only pure content was replaced. User-controlled settings, identities, faces, diagnostics, non-Neutral profiles, backups, and related data were not copied or altered by the installation step. This is an owner-directed local installation, not release qualification, publication, or independent gate approval. See `artifacts/nulltrix4/terminal/terminal-closeout.json`.

## Post-closeout performance-culprit addendum — execution switches

The owner-reported ~15 FPS state was investigated with exact owner-profile replay rather than treated as another broad optimization generation. Evidence: `artifacts/nulltrix4/culprit/culprit-matrix.json`, `precision-matrix.json`, `hard-switch-matrix.json`, and `culprit-summary.json`.

Key measured findings at 720p detailed replay:

- ÉTHER exact: approximately 59.03–59.87 ms processing, about 16.7–16.9 FPS by reciprocal processing mean.
- ÉTHER with only NEOTRIX strength zero: approximately 52.24 ms, about 19.1 FPS. NEOTRIX is therefore not the main remaining cost and is not a global bypass.
- ÉTHER with anatomical refinement hard-disabled: approximately 34.35 ms, about 29.1 FPS.
- ÉTHER with anatomical refinement and GPEN hard-disabled: approximately 27.33 ms, about 36.6 FPS.
- The dominant active-refinement cost is the host landmark/refinement path: crop FaceMesh re-detection, OCULATRIX, PHILTRIX/LIPTRIX geometry/photometric work, host conversion/upload, and synchronization around crop GPEN. In the exact ÉTHER case, `mouth_landmarks_warp` averaged about 20.95 ms; within that region FaceMesh was about 4.67 ms, OCULATRIX about 6.63 ms, and LIPTRIX total about 5.07 ms.
- FP16 SimSwap graph reduced clean-pipeline processing only modestly (about 31.88 to 29.13 ms) and did not materially improve the active-refinement case (about 58.17 to 58.02 ms), confirming that neural precision is not the primary culprit while host refinement remains active. Legacy eager FP16 was much slower than CUDA-graph FP32.

Implemented hard execution switches in the parameter registry, HEARTLINK effective-state mapping, RC3 option gating, and resident GPEN crease routing:

- `neotrix_enabled`
- `refinement_enabled` (master anatomical-refinement bypass)
- `midline_enabled`
- `oculatrix_enabled`
- `philtrix_enabled`
- `liptrix_enabled`
- `crease_enabled`
- `gpen_enabled`

These default to true for compatibility. False is an execution bypass, not merely a zero amplitude. Individual mouth switches also zero their payload inside the shared mouth path, so enabling one mouth section cannot silently re-enable another.

Validation evidence:

- `tests/verify_registry.py`: 257 checks, 0 failed.
- `tests/verify_nulltrix.py`: passed, including focused execution-switch payload-gating tests.
- `tests/verify_shm_protocol.py`: 61/61 passed.
- `tests/verify_cosmetrix.py`: passed.
- Installed-RELEASE smoke: `artifacts/nulltrix4/culprit/release-switch-smoke-summary.json`; validation error null, anatomical refinement reported disabled, approximately 29.79 ms processing / 33.56 reciprocal FPS in the short smoke.

With owner approval, only the affected pure engine/vendor payload files were copied into the live `RELEASE/` installation. `FLUXFORM.exe` was not rebuilt because the GUI loads `engine/parameter_registry.json` externally at runtime. User-controlled settings, identities, faces, diagnostics, profiles, recordings, and backups were not modified. Backup copies of overwritten RELEASE files are in `artifacts/nulltrix4/culprit/release-backup-20261205T233219Z/`; install evidence is `artifacts/nulltrix4/culprit/release-switch-install.json`.

This remains owner-directed local installation evidence, not renewed release qualification or publication approval.
