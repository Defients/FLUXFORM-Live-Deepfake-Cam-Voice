# FLUX//CONTINUUM — Restoration Bakeoff Harness

Phase 4 evidence infrastructure now exists in isolated test tooling. It does
not integrate, select, download, or endorse any successor restoration backend.

## What exists

- `tests/restoration_capture.py` — opt-in fixture recorder used only by test
  harnesses. It captures the exact crop-native backend input and reference
  output as BGR uint8 HWC arrays, plus monotonic invocation metadata and array
  SHA-256 hashes.
- `tests/verify_heartlink.py` — when `FLUXFORM_RESTORATION_FIXTURE_DIR` is set,
  the test harness monkeypatches its own `Bridge.tick` observer and records a
  bounded number of restoration invocations. Production `engine/heartlink.py`
  is not modified for capture.
- `tests/benchmark_restoration.py` — repeated-trial backend benchmark with
  explicit warmup separation, monotonic invocation accounting, payload hash
  verification, latency distribution, CUDA memory statistics, reference-output
  comparison, and temporal frame-to-frame deltas.

Current adapters are intentionally limited to:

- `gpen-legacy` — private reference backend, using the existing restricted
  implementation and user-acquired weights;
- `none` — no-restoration control.

No GFPGAN/RestoreFormer++/VQFR adapter exists yet. Adding one requires rights
review, provenance recording, hash-pinned acquisition, and owner approval before
any production integration is even considered.

## Capture fixtures

From the workspace root:

```bash
root=$(pwd -W)
FLUXFORM_RESTORATION_FIXTURE_DIR="$root/artifacts/restoration-bakeoff/fixtures/gpen-legacy-replay" \
FLUXFORM_RESTORATION_FIXTURE_MAX=32 \
./runtime/python.exe -B tests/verify_heartlink.py \
  --source vendor/dot/src/dot \
  --rc3 vendor/fluxrefine/rc3 \
  --avatar tests/generated/art0.png \
  --target tests/generated/art1.png
```

This uses the existing synthetic replay path. It is a valid reproducibility
fixture, but it is not yet a sufficient diverse quality corpus. Broader lawful
static and motion fixtures remain required before any adoption decision.

## Benchmark

```bash
./runtime/python.exe -B tests/benchmark_restoration.py \
  --fixtures artifacts/restoration-bakeoff/fixtures/gpen-legacy-replay-isolated \
  --provider gpen-legacy \
  --source vendor/dot/src/dot \
  --trials 3 --warmup 1 --graph resident \
  --json artifacts/restoration-bakeoff/gpen-legacy-resident.json
```

Use `--graph native` for the non-resident reference path and `--provider none`
for the control.

## Initial smoke evidence, not adoption evidence

On the validation machine, using an eight-fixture synthetic replay capture from the final isolated
test harness and three measured trials plus one warmup pass:

| adapter | mean latency | p95 | reference comparison |
|---|---:|---:|---|
| no-restoration control | 0.029 ms | 0.036 ms | mean abs diff 4.654, max 104 |
| GPEN Legacy resident graph | 6.244 ms | 8.752 ms | mean abs diff 0.0158, max 1 |
| GPEN Legacy native forward | 18.216 ms | 26.284 ms | mean abs diff 0.0158, max 1 |

These numbers validate that the harness measures the expected backend boundary
and that resident capture provides a large latency advantage in isolation. They
are **not** release performance claims: the benchmark excludes detection,
SimSwap, blending/crease suffixes, compositing, transport and presentation;
the corpus is small and synthetic; graph warm-up behavior and pipeline memory
interactions require broader measurement.

## Rights review

Initial primary-source rights review is documented in
`docs/sanctum/RESTORATION_RIGHTS_REVIEW.md`. RestoreFormer++ and VQFR remain
benchmark candidates; all pretrained weights are currently unverified for
production adoption, and GFPGAN is not a clean permissive successor.

## Required before any successor decision

1. Rights disposition for implementation, weights, license exceptions,
   training-data/redistribution uncertainty, and intended-use restrictions.
2. Diverse lawful fixture corpus covering pose, lighting, skin tone, facial
   hair/makeup/occlusion, motion, and failure cases.
3. Crop-native latency mean/p95/p99, CUDA memory, startup cost, and voice
   co-load impact.
4. Temporal flicker, color stability, identity preservation, eye/teeth/texture
   artifacts, and owner visual review.
5. Pre-registered adoption gates recorded before comparing final rankings.
6. Explicit owner approval. A benchmark pass alone never authorizes production
   integration.
