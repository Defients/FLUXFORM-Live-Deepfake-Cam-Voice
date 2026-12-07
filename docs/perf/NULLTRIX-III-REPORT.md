# FLUX//NULLTRIX III — Integrated Engineering Report

## Governance state

**Qualification incomplete.** Generation III has locally validated benchmark-integrity corrections and one exact renderer-boundary optimization, but it is not private-candidate eligible. No release was promoted, no live `RELEASE/` installation was modified, no immutable artifact was altered and nothing was published.

## Implemented work

1. Corrected benchmark layer isolation and historical variant construction.
2. Preserved real COSMETRIX/DERMATRIX execution inside renderer-inclusive measurement.
3. Added applied-settings and execution-evidence validation to benchmark rows.
4. Added offer-boundary timing and render critical-path reporting.
5. Implemented exact frame-validation reuse in `engine/heartlink.py`.
6. Corrected publication staging default to canonical root `vendor/`.
7. Added exactness regression coverage for on-grid and off-grid pixel differences.

## Evidence summary

Detailed artifacts:

- `docs/perf/NULLTRIX-III-VERITAS.md`
- `docs/perf/NULLTRIX-III-TOPOLOGY.md`
- `docs/perf/NULLTRIX-III-DISCOVERY.md`
- `docs/perf/NULLTRIX-III-ATLAS.md`
- `tests/generated/nulltrix3-offeropt-bench.json`
- `tests/generated/nulltrix3-core-matrix.json`

All 21 corrected core-matrix rows are marked qualified by the harness. These are still one-trial 720p RENDER-layer rows, not release-grade application FPS.

### Dominant bottlenecks found

1. Active refinement remains dominated by crop GPEN/host suffix, crop FaceMesh/mouth/ocular work, detection/alignment and composite/readback. Representative `refinement_active` rows remain approximately 13–15 FPS.
2. Active makeup is dominated by genuine COSMETRIX execution plus output validation. In Gen2, offer cost was 24.53 ms of a 63.94 ms render critical path; COSMETRIX itself was about 14.73 ms.
3. Zero-cosmetic output validation was a pure avoidable CPU cost: approximately 7.08 ms per frame in Gen2.
4. Composite remains large but is not yet properly decomposed into arithmetic versus CUDA synchronization/readback.

### Measured improvement

For the isolated exact validation optimization, two matched trials showed:

- offer boundary: **7.08 ms → 0.23 ms mean**;
- render critical path: **39.11 ms → 32.45 ms mean**;
- unique processed FPS: **25.34 → 30.36 mean** in the matched gpen0 pair.

In the broader one-trial core matrix, selected rows were:

- `gpen0`: pre 23.07 FPS, Gen2 29.45, Gen3 35.67.
- `gpen70`: pre 24.01 FPS, Gen2 27.05, Gen3 30.86.
- `makeup_active`: pre 16.04 FPS, Gen2 15.51, Gen3 17.09.
- `refinement_active`: pre 13.83 FPS, Gen2 13.25, Gen3 14.66.

These broader rows are single-trial evidence and include run-to-run machine variance. They must not be aggregated into a global performance claim.

### Fidelity and correctness evidence

Passed during this phase:

- `tests/verify_nulltrix.py`, including exact equality on-grid/off-grid regression and GPEN zero/reactivation checks.
- `tests/verify_cosmetrix.py`.
- `tests/verify_shm_protocol.py` — 45/45 checks, including passthrough/provenance behavior.
- `tests/verify_dermatrix_integration.py` real-pipeline command-path proof.
- Publication staging and verification from canonical root vendor: 439 files staged, publication boundary clean.

The validation optimization is exact: sparse probes may only prove inequality. If the probe is equal, complete exact `np.array_equal` still runs. Off-grid differences are therefore detected. Provenance semantics were not weakened.

### Source and publication governance

- Canonical root `vendor/` remains the authoritative development tree.
- `packaging/stage_publication.py` now defaults to that canonical tree rather than a generated portable distribution path.
- The export verification reported a clean publication boundary.
- No SANCTUM-pinned RC3 vendor file was modified for Generation III so far.
- Golden Master and live `RELEASE/` were untouched.

## Executive answers

1. **Actual dominant bottlenecks:** active crop refinement/FaceMesh/host-residency boundaries, composite/readback, genuine active COSMETRIX rendering, detection/alignment, and formerly redundant validation scans.
2. **Avoidable portion established:** output validation/provenance scanning was almost entirely avoidable for successful transformed frames and fell from ~7.08 ms to ~0.23 ms. The avoidable fraction of composite and refinement synchronization is not yet established.
3. **Optimizations implemented:** exact validation equality reuse/early inequality proof; corrected benchmark and publication canonical input. No quality-reducing optimization was introduced.
4. **Active refinement improvement:** one-trial Gen2→Gen3 `refinement_active` moved 13.25→14.66 FPS, but this is not yet repeated statistical proof and processing dominates at ~68 ms.
5. **Active cosmetics improvement:** one-trial Gen2→Gen3 `makeup_active` moved 15.51→17.09 FPS; offer fell 24.53→18.32 ms while COSMETRIX itself remained ~14.8 ms.
6. **Application-layer FPS:** not yet qualified. Current numbers are corrected RENDER-layer engine/worker measurements, not GUI presentation FPS.
7. **End-to-end latency:** not fully measured. Render critical path is measured; GUI presentation latency remains outstanding.
8. **VOXTRIX combined performance:** not yet measured.
9. **Visual fidelity:** no intentional visual or numerical semantic change; exactness-focused regression passed. Full visual matrix/endurance remains incomplete.
10. **Privacy/source routing:** focused SHM/provenance and DERMATRIX integration validation passed; no privacy semantics intentionally changed.
11. **SANCTUM/publication integrity:** canonical publication staging and verification passed; no pinned RC3 production source was altered.
12. **Release state:** qualification incomplete.
13. **Strongest unaddressed opportunity:** decompose and reduce active COSMETRIX cost and refinement host/device synchronization without approximation; separately determine how much composite cost is deferred CUDA synchronization.

## Immediate next work

1. Repeat key corrected rows with interleaved multi-trial statistics.
2. Add effect-level COSMETRIX instrumentation and implement exact shared-representation reuse only where proven.
3. Profile compositor arithmetic versus synchronization with CUDA events/profiler evidence.
4. Measure `gpen0_refinement`, mouth-only, ocular-only, DERMATRIX and representative owner profiles.
5. Run 1080p, application/GUI, endurance and VOXTRIX qualification.
