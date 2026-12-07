# FLUX//NULLTRIX IV — VERITAS Benchmark Integrity Report

Status: active implementation checkpoint. Generation IV qualification is not complete.

## Corrections implemented in this phase

1. **Monotonic neural-forward counters.** Benchmark worker instrumentation now wraps the live legacy `process` and resident `process_rgb_tensor` entry points after model construction. Counters are unsampled monotonic execution evidence, unlike timing-stage samples.
2. **Explicit zero-forward validation.** Optimized GPEN 0% rows must show both a bypass-counter increase and zero total monotonic neural-forward invocations in the active measurement window.
3. **Nonzero-forward validation.** Nonzero GPEN rows require positive monotonic invocation deltas when GPEN is relevant. Camera-only cosmetics are marked `gpen_optional` because the irrelevant nonzero GPEN setting does not imply swap restoration should execute.
4. **Exact frame-sequence pairing.** Benchmark-only `scope.finish` and `Bridge.offer` wrappers record `[benchmark_time, capture_sequence, milliseconds]`. Render critical path is calculated only from matching explicit capture sequences; unmatched counts are reported. The successful smoke showed zero unmatched processing/offer spans.
5. **Validated output throughput.** The render sink records `[benchmark_time, sequence]` for each fully rendered/privacy-validated frame reaching the post-validation boundary. Metrics now report sink sequence count, unique sequence count, unique validated-output FPS, repeats and sequence range.
6. **Frozen current variants.** Each benchmark series that includes `gen3-current` copies first-party `engine/` and RC3 overlay content into a unique `artifacts/nulltrix4/variants/series-.../` snapshot before execution. Initial/final hash evidence is compared; mutation invalidates the series.
7. **Harness identity.** Benchmark JSON records SHA256 identifiers for `benchmark_nulltrix.py` and `benchmark_parity.py`.
8. **Shared baseline freeze.** After the first smoke, the harness was further corrected so the Gen3 snapshot series also freezes the shared DOT baseline source and uses that frozen source for the series.

## Smoke evidence

`tests/generated/nulltrix4-veritas-smoke.json` completed with no errors and stable variant hashes before the final shared-baseline freeze edit.

- Gen2 gpen0: unique processed FPS 26.20; paired critical path mean 37.58 ms; render sink 109/109 unique sequences; zero monotonic GPEN forward invocations.
- Frozen Gen3 gpen0: unique processed FPS 33.81; paired critical path mean 29.66 ms; render sink 137/137 unique sequences; zero monotonic GPEN forward invocations.
- Both rows had zero unmatched processing/offer sequence spans.

This smoke validates the instrumentation path, not final performance qualification.

## Remaining VERITAS limitations

- The corrected shared-baseline freeze smoke has now passed (`tests/generated/nulltrix4-baselinefreeze-smoke2.json`), but it is still a smoke rather than a repeated comparative qualification matrix.
- Five-trial principal matrices, 1080p, application-layer and combined VOXTRIX measurement remain incomplete.
- Window integrity currently validates applied final state plus execution counters; full per-window revision/tracking/provenance rejection semantics need further consolidation.
- DERMATRIX healing-specific fixture proof remains incomplete.
- GUI presentation FPS is not represented by the RENDER sink.
- The pre-NULLTRIX variant remains partial historical evidence.

## Midpoint evidence additions

- Repeated matched COSMETRIX evidence is now available in `tests/generated/nulltrix4-cosmetrix-matched.json`; medians show a modest non-regressing improvement but substantial machine variability.
- Moving-mask cache qualification is in `tests/generated/cosmetrix-motion-capacity.json`; capacity 96 was not retained because output was not invariant under capacity and hit behavior did not improve.
- Detailed host/device refinement attribution is in `tests/generated/nulltrix4-refinement-attribution.json`. CUDA event spans are now collected alongside host stage windows where available.
- A benchmark failure caused by an incorrect overlay replacement is preserved as negative evidence at `tests/generated/nulltrix4-refinement-composite-overlay-failure.json`; fail-closed behavior worked as intended.

Remaining limitations are unchanged: no application-layer matrix, no 1080p matrix, no endurance matrix, no VOXTRIX co-load qualification, no final five-trial principal matrix, and no release qualification.
