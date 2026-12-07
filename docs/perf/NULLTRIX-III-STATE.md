# NULLTRIX III working state (durable handoff)

- Corrected render benchmark harness implemented in `tests/benchmark_nulltrix.py` and `tests/benchmark_parity.py`.
- Exact frame-validation optimization implemented in `engine/heartlink.py` (`frames_equal_exact`); regression added to `tests/verify_nulltrix.py`.
- Passed: `verify_nulltrix.py`; `verify_cosmetrix.py`; `verify_shm_protocol.py` (45/45); `verify_dermatrix_integration.py` real pipeline; publication staging/verification from canonical root vendor (439 staged files, boundary clean).
- Isolated optimization evidence: `tests/generated/nulltrix3-offeropt-bench.json`: Gen2 offer mean 7.0835 ms vs Gen3 0.2279 ms; Gen2 FPS mean 25.3369 vs Gen3 30.3634 across two matched gpen0 trials. All rows qualified.
- Core matrix currently being written to `tests/generated/nulltrix3-core-matrix.json` by background shell `6c70a1`.
- Important partial rows already observed in core matrix:
  - gpen0 pre/gen2/gen3 FPS 23.07/29.45/35.67; pre had 167 GPEN-forward samples at zero strength, gen2/gen3 had zero.
  - gpen70 pre/gen2/gen3 FPS 24.01/27.05/30.86.
  - refinement_active gen2/gen3 FPS 13.25/14.66; processing ~68.5/67.6 ms. This workload is GPEN70+refinements, not gpen0.
  - makeup_active gen2/gen3 FPS 15.51/17.09; gen2 processing 39.41 ms and offer 24.53 ms; gen2 COSMETRIX mean 14.73 ms; gen2 execution proof frames/rendered delta 125/125.
- Pre-nulltrix variant is only a partial historical reconstruction because recovery lacks a complete historical RC3 overlay.
- Do not edit engine while the matrix process is running; wait for shell `6c70a1` completion.
- Still incomplete: 1080p matrix, application/GUI validation after this change, endurance, VOXTRIX, active-profile optimization beyond validation scan, full repeated statistics.
