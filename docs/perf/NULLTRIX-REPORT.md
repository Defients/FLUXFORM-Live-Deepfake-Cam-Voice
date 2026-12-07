# FLUX//NULLTRIX — Zero Redundancy Engineering Report

Date: 2026-12-05  
Workspace backup before mutation: `recovery/nulltrix-pre-20261205T181829Z/`

## Scope completed in this increment

Implemented and validated the first risk-controlled NULLTRIX increment:

1. crop-native GPEN zero-forward elimination;
2. COSMETRIX configured/effective/execution state separation;
3. COSMETRIX per-effect and group-level zero-amplitude bypasses;
4. DERMATRIX rendering/lifecycle separation at zero strength;
5. truthful first-pass worker telemetry for those states;
6. deterministic regression tests and hash-pinned source migration.

This is not yet the complete engine-wide NULL//DISCOVERY program. NEOTRIX already had effective-zero filtering and was not rewritten. No visual-quality reduction, frame skipping, arbitrary threshold, preset mutation, dependency addition, Golden Master modification, or `RELEASE/` update was introduced.

## Authoritative-source reconciliation

`engine/heartlink.py` stages `vendor/dot/src/dot`, verifies every pinned file, copies it to a temporary tree, overlays `vendor/fluxrefine/rc3/updates`, and then applies HEARTLINK compatibility patches. Therefore the runtime-authoritative GPEN files are the RC3 overlay copies:

- `vendor/fluxrefine/rc3/updates/src/dot/simswap/option.py`
- `vendor/fluxrefine/rc3/updates/src/dot/simswap/flux_resident.py`

not the baseline `vendor/dot/src/dot/simswap/*.py` copies.

A pre-existing reconciliation defect was discovered: the main-line `SOURCE_MANIFEST` constant was `a9cc60a0…`, while the actual linked vendored tree and all inspected release/candidate copies hash to `78ecfcb5…`. The workspace `vendor` path is a junction to `dist/PORTABLE/FLUXFORM/vendor`; no separate post-SANCTUM source tree was present. To make the actual bits and validation chain coherent, the three paired constants were reconciled to the real linked tree (`78ecfcb5…`). This does not sanitize the pre-existing `run_omnitrix.bat` privacy residue and must not be represented as completing SANCTUM. It is a workspace integrity reconciliation, documented here rather than concealed. The SANCTUM ledgered migration remains an unresolved release-governance discrepancy requiring owner review.

The GPEN overlay migration updated:

- `src/dot/simswap/option.py` → `38a44b03a043d0c3f264966074445b63f1fd7ec71f3b128a0a728d8e98bd9f7d`
- `src/dot/simswap/flux_resident.py` → `47b6280179bc63488b65dddf9e9d22124bda2d927c04f5d2a7b527d513cc0d6c`
- `update_hashes.json` manifest digest → `790a6206d3ca18c1d31b2b2b59176e45c2a7f89ed6fc74ffc014af65c62e7412`

`UPDATE_MANIFEST` was migrated together in `engine/heartlink.py`, `engine/portable_runtime.py`, and `tests/benchmark_parity.py`.

## Effective-State Execution Map

### GPEN crop-native restoration

- Configured: `gpen_strength` in `[0,1]`, hot-reloaded without worker restart.
- Effective: exactly zero means the enhanced crop contributes zero to the blend.
- Execution:
  - zero strength: FaceGAN forward is not called;
  - nonzero strength: existing inference path is unchanged;
  - no dead zone is introduced.
- Preserved independently required operations: raw crop download/conversion, color match, crop resize, float/byte rounding semantics, crease smoothing, FLUXDETAIL resize/detail behavior, host mouth handoff, upload boundary, downstream landmark edits, compositing, and model residency.
- Telemetry: `gpen_forward_bypassed_zero` and `residency_forward_bypassed_zero` count omitted inference-bearing frames.

The legacy route performs the same numerical zero-strength byte round trip without creating or invoking the enhanced inference result. The resident route uses `blend_rgb_zero`, byte-parity equivalent to multiplying the discarded enhancement by zero, while retaining the existing prepare/suffix/residency route.

The full-frame legacy GPEN route was inspected but not changed. It does not currently participate in the crop-native strength blend semantics in the same way and requires independent design before optimization.

### COSMETRIX

Configured state remains the historical toggle semantics in `active`/`cosmetic_active`; this prevents amplitude changes from changing camera-only routing. New derived state is computed once in `configure()`:

- `effect_effective`: per-effect amplitude contribution;
- `complexion_effective`, `eyes_effective`, `lips_effective`, `creative_effective`: group predicates;
- `cosmetic_effective`: any cosmetic pixel contribution;
- `execution_active`: pixel work or DERMATRIX lifecycle required;
- `render_active`: actual rendering/healing contribution;
- `camera_route_active`: explicit camera-only routing under existing configured semantics.

Per-effect amplitude controls now used:

- foundation/concealer/contour/highlight/blush: intensity;
- redness reduction: redness amount;
- lip color: opacity, with the existing independent gloss specular contribution preserved;
- lip gradient: shared lip opacity;
- eyeshadow/eyebrow: intensity;
- freckles: density and opacity.

Zero-valued shape, color, softness, feathering, coverage, finish and placement controls are not treated as master activity controls.

Execution consequences:

- fully ineffective cosmetics return the input frame unchanged;
- an ineffective complexion group no longer extracts/resizes the face ROI;
- ineffective individual complexion effects no longer generate masks or compositing passes;
- lip geometry adaptation is not computed when no lip cosmetic can render;
- user toggles and profile values are not mutated.

Important semantic discovery: lip `specular` is currently independent of lip opacity when finish is `gloss`. Therefore zero opacity is not always a mathematical no-op under the existing implementation. NULLTRIX preserves that existing contribution rather than hiding a behavior change as optimization. A future semantic decision should determine whether opacity is intended to scale specular as part of overall lip opacity.

### DERMATRIX

- `derma_active` remains lifecycle state.
- `derma_render_active` additionally requires nonzero blemish strength.
- At zero strength, queued manual actions, persistence, automatic discovery and target identity maintenance continue; healing/inpainting is skipped and the debug state is `maintenance_only`.
- Manual marks are not deleted and strength reactivation does not require worker restart.

## Measured evidence

Focused deterministic zero-amplitude comparison using the same procedural 720p fixture, baseline module loaded from the pre-change backup:

| Configuration | Baseline | Optimized |
|---|---:|---:|
| Foundation enabled, intensity 0% | mean 5.5462 ms, p95 7.4243 ms, min 3.8982 ms | mean 0.0087 ms, p95 0.0147 ms, min 0.0021 ms |

This is a renderer-stage microbenchmark, not a whole-pipeline FPS claim. It demonstrates elimination of real CPU work in the configured-but-ineffective state. Fully active profiles are not claimed to accelerate by this amount.

GPEN testing proved the neural forward call count is zero at 0% and one at 1% in the deterministic fake-FaceGAN contract test. Real neural inference time was not measured in this increment; no GPU FPS improvement is claimed yet.

## Validation evidence

Passed:

- `./runtime/python.exe -B tests/verify_cosmetrix.py` — all existing deterministic COSMETRIX/DERMATRIX renderer tests passed; advanced-all timing mean 12.02 ms, p95 14.18 ms, min 10.27 ms.
- `./runtime/python.exe -B tests/verify_nulltrix.py` — zero/ nonzero state, routing, pixel identity, GPEN forward count, zero output parity and resident blend parity passed.
- `PYTHONPATH=engine ./runtime/python.exe tests/verify_shm_protocol.py --json tests/generated/verify-shm-protocol.json` — 45/45 passed, including provenance and passthrough cases.
- Python compile checks passed for all modified Python files.
- Hash-pinned staging verification passed after manifest reconciliation.

`tests/verify_dermatrix_integration.py` passed the real command-path/pipeline proof: revisions applied, manual add/remove/re-add/clear behavior persisted correctly, maximum manual target count was 1, maximum healed count was 1, final manual target count was 0, and the final store was empty. GUI benchmark qualification has not yet been performed, so no end-to-end FPS or latency improvement is claimed.

## Changed files and rationale

- `vendor/fluxrefine/rc3/updates/src/dot/simswap/option.py` — skip discarded crop-native FaceGAN inference at exact zero strength while preserving raw-crop semantics.
- `vendor/fluxrefine/rc3/updates/src/dot/simswap/flux_resident.py` — equivalent zero-forward bypass for the resident path without bypassing residency itself.
- `vendor/fluxrefine/rc3/update_hashes.json` — reviewed pin migration for the two overlay files.
- `engine/heartlink.py` — pin constants, camera-route predicate use, execution/provenance telemetry.
- `engine/portable_runtime.py` — paired manifest constants for portable validation.
- `tests/benchmark_parity.py` — paired manifest constants for benchmark staging.
- `engine/cosmetrix.py` — configured/effective/execution state, group and effect bypasses, DERMATRIX maintenance-only zero rendering.
- `tests/verify_nulltrix.py` — focused deterministic regression coverage.
- `docs/perf/NULLTRIX-REPORT.md` — this engineering record.

## Remaining risks and required follow-up

1. Complete GUI transition and release-matrix validation.
2. Perform matched baseline/optimized replay benchmarks at 720p60 and 1080p60 before claiming end-to-end FPS/latency improvements.
3. Resolve the SANCTUM source-manifest discrepancy intentionally; do not leave it implicit.
4. Decide whether lip opacity should semantically scale gloss specular; current behavior is preserved.
5. Audit full-frame GPEN independently before changing it.
6. Continue NULL//DISCOVERY for PHILTRIX, LIPTRIX, FLUXDETAIL, FLUXSHADOW, CAMTRIX, PORTAL, SPECTRIX and VOXTRIX only with measured evidence.

## Release-candidate assessment

Not yet eligible for a new private release candidate. The implemented zero-reduction behavior is deterministic and locally validated, but release candidacy requires the outstanding real-pipeline integration result, GUI regression qualification, matched benchmarks, and explicit resolution of the SANCTUM/source-tree inconsistency.
