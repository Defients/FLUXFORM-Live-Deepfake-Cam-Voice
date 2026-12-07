# FLUX//NULLTRIX III — Discovery Ledger

## Implemented Generation III changes

### G3-01 — Exact output-validation reuse

- **Class:** B/C — exact reuse plus equivalent execution order.
- **Confirmed bottleneck:** renderer-boundary validation cost approximately 7.08 ms mean in the matched Gen2 `gpen0` corrected render measurement.
- **Root cause:** successful transformed frames paid full-frame `np.array_equal` scans in output verification and again in provenance derivation. NumPy equality does not expose an early-out fast path for ordinary differing frames.
- **Implementation:** `engine/heartlink.py` now uses a deterministic sparse probe to prove inequality cheaply, falls back to complete exact equality whenever the probe is equal, computes the result once in `offer()` and reuses the exact outcome in provenance.
- **Correctness contract:** exact equality semantics preserved. An off-grid pixel difference was regression-tested and must still compare unequal; a false negative is impossible because probe equality never skips the complete comparison.
- **Measured isolated effect:** offer boundary reduced from 7.08 ms mean to 0.23 ms mean in two matched Gen2/Gen3 trials; render critical path reduced from 39.11 ms to 32.45 ms in that pair. See `tests/generated/nulltrix3-offeropt-bench.json`.
- **Rollback:** restore the two direct full-frame comparisons in `offer()`/`provenance()`; no data migration or persistent state involved.

### G3-02 — Correct renderer-inclusive benchmark boundary

- **Class:** measurement correctness, not an application optimization.
- **Implementation:** `tests/benchmark_parity.py` distinguishes transform/render layers, preserves production `Bridge.offer()`, adds a narrow render sink and records raw stage windows. `tests/benchmark_nulltrix.py` stages isolated first-party variants, validates applied settings/execution and derives render critical path.
- **Reason:** prior cosmetic rows could not substantiate cosmetic performance because the no-op offer suppressed COSMETRIX. Historical rows also shared current first-party engine code.

### G3-03 — Canonical publication input

- **Class:** source governance correction.
- **Implementation:** `packaging/stage_publication.py` now defaults to the independently owned root `vendor/` tree rather than a generated portable distribution path.
- **Validation:** staging and verification completed cleanly in `artifacts/publication-nulltrix3/FLUXFORM`: 439 staged files, 440 verified manifest entries/files reported by the verifier, publication boundary clean.

## Confirmed bottlenecks

1. **Renderer validation/provenance scans:** confirmed and corrected as above.
2. **Detection/alignment:** commonly a large visible stage cost, but part is overlapped by FLUXCORE; profiler attribution remains incomplete.
3. **Composite/readback:** commonly a dominant stage. It is not yet known how much is arithmetic versus synchronization/readback.
4. **Host crop refinement:** legacy GPEN plus mouth/ocular operations cross host/device boundaries. Existing `host_mouth_handoff` already consolidates part of this interval; further consolidation must preserve byte/rounding semantics.

## Rejected or deferred hypotheses

- **ROI compositor as silent default:** deferred. It is an existing opt-in numerical/performance mode, not a Generation III exact improvement, and must not become default merely because it is faster.
- **Approximate output equality:** rejected. The implemented probe is exact because it can only prove inequality; equality still requires complete comparison.
- **Counting output repeats as processed frames:** rejected by benchmark design; unique transformed frames are counted.
- **Hidden cosmetics skipping:** rejected. Render-layer rows must demonstrate actual COSMETRIX invocation for active cosmetic workloads.

## Previously existing optimizations rediscovered

- FLUXCORE one-frame-ahead detection packet pipeline.
- FLUXRESIDENT opt-in CUDA crop residency with exact legacy audit/reference gating.
- Host mouth handoff consolidation for GPEN + mouth/ocular refinement.
- Packed/full compositor implementations and explicit ROI modes.
- COSMETRIX ineffective-state bypass, confidence skip, immutable mask cache and selective active flags.
- DERMATRIX lifecycle execution even when rendering strength is zero.

## Files modified for Generation III so far

- `engine/heartlink.py`
- `tests/benchmark_parity.py`
- `tests/benchmark_nulltrix.py`
- `tests/verify_nulltrix.py`
- `packaging/stage_publication.py`
- `docs/perf/NULLTRIX-III-TOPOLOGY.md`
- `docs/perf/NULLTRIX-III-VERITAS.md`
- `docs/perf/NULLTRIX-III-DISCOVERY.md`

Generation III has not altered SANCTUM-pinned RC3 vendor source files so far.

## Open investigations

- Active COSMETRIX effect-level cost under corrected render measurement.
- DERMATRIX active healing lifecycle cost.
- Compositor arithmetic-versus-synchronization attribution.
- Safe overlap opportunities that do not increase end-to-end latency.
- Combined visual + VOXTRIX contention.
- 1080p behavior and endurance.
