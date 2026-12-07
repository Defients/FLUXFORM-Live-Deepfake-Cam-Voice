# COSMETRIX performance optimization plan

Context: `cosmetrix.apply()` runs every frame in the heartlink hot path (added post-Nov-30).
With a cosmetic-heavy profile (e.g. mesofar: 83 active params) it roughly halves throughput
(30fps -> 14.5fps at 720p). GPU sits at ~47% — the pipeline is CPU-serialization bound.
Scan cadence is ALREADY implemented: `_service_derma_detection` scans only `frames % 12 == 0`.

## Measured-cost caveat
Before implementing, measure first: run the engine with a cosmetic profile and read
`cosmetrix_mean`/`cosmetrix_p95` in session metrics, plus per-stage timing if added.
Do not assume which stage dominates — instrument `_complexion`, `_eyes`, `_lips`,
`_creative`, `_blemish` separately (wrap each in perf_counter in `apply`).

## Work items (in value order)

### 1. Mask caching keyed on landmark displacement (biggest win)
- `_foundation_alpha` (and per-stage masks in `_complexion`, `_eyes`, `_lips`, `_creative`)
  rebuild polygon masks every frame, but masks depend ONLY on facial geometry (points),
  not frame content.
- Implement: cache keyed on quantized landmark positions. Quantize the relevant points
  (translate+scale-normalized by eye distance) to a tolerance grid (e.g. 1.5% of eye
  distance); cache hit when displacement below threshold. Invalidate on: frame shape
  change, work-scale change, parameter revision change (feathering/intensity affect mask).
- Cache storage: small dict keyed by (stage, quantized-geometry-tuple) with LRU cap ~8.
- polygon_mask calls in `_detect_derma_marks` need no caching (runs every 12 frames only).

### 2. Lower internal resolution for remaining stages
- `_complexion` already works at 0.38 scale. Audit `_eyes`, `_lips`, `_creative`, and
  DERMATRIX healer ROI sizes — downsample blend work where full-res isn't perceptually needed.
- `_manual_inpaint_cluster` ROI is already tight; verify radius scaling.

### 3. GPU-resident blending
- Replace numpy alpha-blend passes with torch CUDA ops on GPU tensors where the pipeline
  is already GPU-resident (see flux_resident.py patterns — keep_on_host). Biggest
  architectural piece; do LAST and behind a config flag (`cosmetrix_device = auto/cpu/cuda`).
- Fallback must remain CPU numpy for correctness parity. Verify with tests/verify_cosmetrix.py
  and tests/verify_dermatrix_integration.py (both must pass).

## Verification (mandatory after each item)
```
./runtime/python.exe -B tests/verify_cosmetrix.py
./runtime/python.exe -B tests/verify_dermatrix_integration.py --source vendor/dot/src/dot --rc3 vendor/fluxrefine/rc3 --avatar tests/generated/art0.png --target tests/generated/art1.png
```
Plus visual check: identical landmarks/params before-after must produce visually identical
makeup (cache-hit determinism test: same points twice -> identical output bytes).

## Files
- engine/cosmetrix.py — all implementation
- No pin/manifest impact (first-party file, not hash-pinned — verify before assuming)
