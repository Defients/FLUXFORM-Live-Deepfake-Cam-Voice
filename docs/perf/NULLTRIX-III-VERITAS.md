# FLUX//NULLTRIX III — VERITAS Benchmark Integrity Report

## Status

Corrected benchmark architecture implemented and smoke-qualified. This report distinguishes established evidence from remaining limitations.

## Prior methodological defects

1. **Cosmetic execution was accidentally removed.** The old engine benchmark replaced `Bridge.offer()` with a no-op. Production `offer()` invokes `cosmetrix.apply()` before validation and publication, so the override suppressed COSMETRIX/DERMATRIX as well as output transport.
2. **Historical comparison was not isolated.** `tests/benchmark_nulltrix.py` reconstructed a historical RC3 overlay but loaded the same current first-party `engine/` implementation for both variants.
3. **Render cost attribution was incomplete.** `scope.finish()` occurs immediately before production `offer()`. The legacy `processing` span therefore omitted COSMETRIX and validation even though those synchronous operations affect loop throughput.
4. **Workload intent was insufficiently proven.** Submitting settings did not by itself prove acknowledgement, effective application, model execution or cosmetic renderer invocation.
5. **Audit/reference GPEN samples could be misread as steady-state cost.** FLUXRESIDENT deliberately runs exact legacy reference operations during startup/periodic audits.

## Corrected measurement layers

| Layer | Included | Explicitly excluded |
|---|---|---|
| `transform` | capture/detection/alignment/swap/restoration/refinement/composite | `Bridge.offer()` entirely |
| `render` | transform plus production COSMETRIX/DERMATRIX, validation and provenance | publication write/presentation selected at the benchmark sink boundary |
| `transport` | render plus selected output-boundary transport behavior | downstream GUI presentation unless separately measured |
| `application` | genuine GUI/worker/shared-memory/presentation pipeline | not yet the primary corrected matrix layer |
| `combined` | visual plus active VOXTRIX | not yet qualified |

The render sink replaces only the output-boundary write/publication operation after the real production `offer()` body has executed. It does not move COSMETRIX to an artificial location or alter its inputs, tracking state, ordering or geometry.

## Historical variant construction

Variants are staged under `artifacts/nulltrix3/variants/`:

- `pre-nulltrix`: recoverable pre-NULLTRIX first-party engine plus the sparse recoverable RC3 evidence. This is a **partial historical reconstruction**, because the recovery set does not contain a complete pre-NULLTRIX RC3 overlay.
- `gen2`: frozen Generation II first-party engine plus current/pinned RC3 overlay evidence.
- `gen3-current`: current working implementation, frozen into an isolated worker tree for each benchmark run.

The benchmark writes staged variant manifests and passes benchmark-local source/update manifest overrides to isolated worker processes. Production manifest verification is not weakened. Recovery evidence is copied, not mutated.

## Applied-workload qualification

Each corrected row is rejected unless the worker demonstrates, where applicable:

- exact output dimensions;
- benchmark source and overlay markers;
- acknowledged settings revision;
- applied revision matching acknowledgement;
- effective applied parameter values matching requested controls;
- model/device/readiness state;
- compositor execution mode;
- no frame-size or payload errors;
- zero-GPEN workloads perform no measured GPEN forward in Generation II/III;
- cosmetic workloads execute COSMETRIX when nonzero effects are active.

Raw per-frame stage windows are retained in benchmark JSON for audit. Invocation counters are deltas across the measurement window rather than assumptions from configuration submission.

## Render critical-path metric

Generation III measures `offer_render_validation` by wrapping the production offer implementation in benchmark worker processes. When paired per-frame samples exist, the report pools:

`render_critical_path = processing + offer_render_validation`

This avoids representing transform-only `processing` as full renderer cost. It still does not claim GUI presentation latency.

## Statistical methodology now in use

- deterministic alternating/randomized ordering seed;
- independent trials where requested;
- warmup before measurement;
- raw per-frame stage windows;
- percentile calculation from individual frame samples;
- explicit errors and qualification rejection;
- recorded hardware/runtime/device state;
- identical avatar, target replay, capture request, scheduler priority/affinity and compositor request across compared variants.

## Remaining limitations

1. Several current rows remain one-trial or short-window evidence and must not be represented as release-grade application FPS.
2. FPS windows are one-second samples; small sample counts limit confidence.
3. `render` is renderer-inclusive but not a complete GUI presentation measurement.
4. CUDA work is asynchronous and detector work overlaps one frame ahead; stage means are attribution evidence, not additive serial costs.
5. Occasional FLUXRESIDENT reference/audit operations must be excluded or annotated rather than averaged into steady-state restoration cost.
6. VOXTRIX/combined and 1080p matrices are not yet qualified.

## Acceptance status

VERITAS prerequisites are materially corrected for the current RENDER-layer benchmark path: cosmetic execution is preserved, historical implementations are isolated, application state is verified, layers are explicit and invalid rows are marked. Application-layer, combined-audio and 1080p qualification remain incomplete.
