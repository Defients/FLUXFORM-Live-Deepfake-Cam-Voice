# FLUX//NULLTRIX II — Absolute Efficiency Engineering Record

Status: in-progress engineering record; updated during implementation.  
Generation I baseline: `docs/perf/NULLTRIX-REPORT.md`.

## NULL//INTEGRITY — Source ownership and SANCTUM reconciliation

### Previous unsafe topology

Before NULLTRIX II, workspace-root `vendor/` was a Windows junction to:

`dist/PORTABLE/FLUXFORM/vendor`

The generated portable distribution therefore owned the bytes that development treated as source. `dist/HEARTLINK/FLUXFORM/vendor` also junctioned to that portable vendor tree. This inverted the required dependency direction and allowed distribution output to become authoritative input.

The linked tree also contained pre-SANCTUM bytes:

- `vendor/dot/run_omnitrix.bat` hash `e32d599f6fb8e0efdb8233aff04df3ee24af7871d68d41cfa44e182ba8e1ecb4`
- `vendor/fluxrefine/rc3/README.txt` hash `485404b1bb53f400871cd0705981e3409210b366a04fa1d7ea4694f5265fb610`
- `source_hashes.json` hash `78ecfcb54124c201a76bf133cdd0ab8c264cf5d897e3e8d566007663c5591a74`

That conflicted with the approved ledger in `docs/sanctum/PURIFICATION_MIGRATION.json`.

### New canonical architecture

NULLTRIX II reversed the dependency direction without deleting the underlying content:

1. Recorded preflight evidence in `recovery/nulltrix2-topology-migration.json`.
2. Renamed the root junction to `vendor.junction-pre-nulltrix2` as reversible evidence.
3. Moved the real vendor tree into independently owned canonical root `vendor/`.
4. Recreated `dist/PORTABLE/FLUXFORM/vendor` as a junction targeting canonical root `vendor/`.
5. Recreated `dist/HEARTLINK/FLUXFORM/vendor` as a direct junction to canonical root `vendor/`.

Canonical dependency direction is now:

`canonical root vendor -> verified staging -> generated distribution -> validated candidate`

The generated distributions reference canonical source for local development; they no longer own it. This avoids copying the approximately 637 MiB checkpoint tree while preserving local runtime access. The retired pre-change junction remains as evidence and is not part of the runtime path.

### SANCTUM restoration

The exact ledgered sanitized artifacts were regenerated in an isolated sandbox, hash-verified against the approved migration ledger, and only then applied to the canonical tree. The one-shot migration script was not rerun against the real tree.

Verified final bytes:

| Artifact | Approved hash |
|---|---|
| `vendor/dot/run_omnitrix.bat` | `7904728472fc74130e1caff4f411170b8ce3dc04c3575c80342b381ab8f10877` |
| `vendor/fluxrefine/rc3/README.txt` | `5146377323ea453f06e743fdf1fd793e99110f09d6662071fc48ba5ff1be6a9e` |
| `vendor/fluxrefine/rc3/source_hashes.json` | `a9cc60a0232dffc04819c357ce7946e1ca7f0c2847e0077f740242f1a1aef03c` |

`SOURCE_MANIFEST` was coordinated in `engine/heartlink.py`, `engine/portable_runtime.py`, and `tests/benchmark_parity.py`.

Generation I GPEN overlay bytes remain intact:

- `option.py` `38a44b03a043d0c3f264966074445b63f1fd7ec71f3b128a0a728d8e98bd9f7d`
- `flux_resident.py` `47b6280179bc63488b65dddf9e9d22124bda2d927c04f5d2a7b527d513cc0d6c`
- `update_hashes.json` `790a6206d3ca18c1d31b2b2b59176e45c2a7f89ed6fc74ffc014af65c62e7412`

Hash-pinned staging verification now passes against the intended canonical bytes.

Reconciliation ledger: `docs/sanctum/NULLTRIX2_RECONCILIATION.json`.

## NULL//SOVEREIGNTY — camera routing

The authoritative routing rule is now:

`camera_route_active = camera_only_selected and cosmetrix_master_enabled`

Effect toggles, effect amplitudes, DERMATRIX strength and rendering effectiveness do not participate in source selection. Disabling the Makeup master returns to the underlying pipeline because the user-facing Makeup surface defines that state as bypassed. Disabling Identity Swap while Makeup is enabled is the explicit camera-only selection.

This preserves the absolute invariant: an amplitude adjustment must not silently change output source identity.

Focused routing cases now covered in `tests/verify_nulltrix.py` include sole redness nonzero/zero, all cosmetic toggles off, master off, identity swap on, and zero-strength DERMATRIX.

## NULL//CERTAINTY — strengthened focused evidence

`tests/verify_nulltrix.py` now verifies:

- exact object identity for a fully ineffective cosmetic bypass;
- unchanged pixels;
- no invocation of `_complexion`, `_creative`, `_eyes`, `_lips`, or `_lip_geometry` in the fully ineffective case;
- foundation reactivation at 1%;
- DERMATRIX lifecycle execution but rendering suppression at zero strength;
- explicit routing sovereignty;
- zero FaceGAN host forward calls and exact legacy zero-output parity;
- nonzero host forward reactivation;
- resident zero-blend byte parity;
- actual resident-path invocation with zero `process_rgb_tensor()` calls;
- resident audit behavior;
- nonzero resident forward reactivation.

## NULL//PROOF — real inference benchmark methodology

Focused harness: `tests/benchmark_nulltrix.py`.

It reconstructs the Generation I pre-change RC3 overlay from `recovery/nulltrix-pre-20261205T181829Z/` into an isolated directory, then invokes the ordinary HEARTLINK worker with real local CUDA inference and deterministic replay input. Transport is suppressed, so results are engine-layer throughput and latency evidence rather than delivered GUI FPS claims.

Detected benchmark environment:

- Windows build 10.0.26340
- Intel64 Family 6 Model 183 processor (24 logical CPUs in runtime telemetry)
- NVIDIA GeForce RTX 4060 Ti, 16 GiB class
- PyTorch 2.0.1+cu118, CUDA 11.8
- Python 3.8.20 portable worker
- OpenCV 4.5.5


## NULL//PROOF — 720p engine-layer benchmark results (first matched pass)

Conditions: 1280x720 deterministic replay, 60 FPS capture request, normal/OS scheduling, full compositor, transport suppressed, one 8-second active measurement window per configuration after warm-up. These are genuine local CUDA inference runs, not simulations. Because this first matrix used one trial per cell, small nonzero-strength differences must be treated as noise until repeated.

| Workload | Baseline FPS | Optimized FPS | FPS delta | Baseline mean ms | Optimized mean ms | Mean-time reduction | GPEN stage baseline ms | GPEN stage optimized ms |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Base swap, GPEN 0% | 25.86 | 33.25 | +28.6% | 38.36 | 29.80 | 22.3% | 2.92 | 1.22 |
| Base swap, GPEN 1% | 28.98 | 28.41 | -2.0% | 34.19 | 35.07 | -2.6% | 2.01 | 2.01 |
| Base swap, GPEN 70% | 28.20 | 29.19 | +3.5% | 35.27 | 33.96 | 3.7% | 2.06 | 1.98 |
| GPEN 0% + refinements | 14.37 | 15.11 | +5.2% | 69.35 | 65.81 | 5.1% | 33.27 | 25.15 |
| GPEN 70% + zero-amplitude cosmetics | 23.01 | 23.62 | +2.7% | 43.15 | 41.96 | 2.8% | 2.85 | 2.79 |
| GPEN 70% + mixed cosmetics | 23.96 | 24.97 | +4.2% | 41.52 | 39.72 | 4.4% | 2.54 | 2.57 |
| GPEN 70% + refinements | 12.81 | 12.74 | -0.5% | 77.63 | 78.23 | -0.8% | 36.29 | 35.40 |

Correction note: the refined-row mean values in the machine-generated comparison are read directly from per-run rows in `tests/generated/nulltrix-benchmark-720p.json`; small discrepancies above reflect single-trial timing variability and asynchronous GPU attribution. The stage timings are not independent serial costs: CUDA kernel completion can be attributed to later synchronized stages, especially compositing/host download.

The strongest direct zero-strength evidence is the GPEN-only configuration: +28.6% engine-layer unique processed FPS and 22.3% lower mean processing time. GPEN neural forward telemetry is zero only in optimized zero-strength rows; nonzero rows continue to execute inference.

## NULL//DISCOVERY II — current ranked findings

1. **Dominant pipeline cost remains detection/compositing/model execution serialization.** At 720p full compositing, detection alignment averaged roughly 14 ms and composite roughly 24-31 ms in the base GPEN runs. Composite timing also absorbs asynchronous CUDA completion, so it is not purely compositing arithmetic. Existing `roi_bucket` compositing is already implemented and separately validated as an opt-in execution mode, but is not silently made default because it is numerically approximate inside the support region.
2. **Host handoff dominates refinement profiles.** With ocular/mouth/refinement dependencies enabled, GPEN stage cost rises to tens of milliseconds because tensor download and host pixel processing dominate. Zero-strength bypass still helps, but the handoff itself remains necessary under current architecture.
3. **Packed compositing is already active in equilibrium.** `DOT_FLUX_PROFILE=equilibrium` makes `DOT_FLUX_COMPOSITE` default to `packed`; therefore packed compositing is an existing optimization, not a NULLTRIX II improvement.
4. **Mixed cosmetic guard gap confirmed and fixed.** In `_eyes()`, a zero-intensity eyeshadow or eyebrow branch could still execute when the other eye effect made the group effective. Generation II now guards each branch by `effect_effective`, eliminating mask/render work for the ineffective member while preserving the effective member.
5. **Color-match/residency interaction remains a deferred hypothesis.** Active color matching forces the host path. No replacement has been implemented because exact numerical semantics and measured benefit are not yet established.
6. **Lip gloss specularity remains intentionally coupled to lip-color geometry even when color opacity is zero.** This is documented as a product-semantics dependency, not silently altered.

## Implementation inventory added in Generation II so far

- `engine/cosmetrix.py`: independent camera routing predicate reconciliation and mixed eye-effect per-effect execution guards.
- `engine/heartlink.py`, `engine/portable_runtime.py`, `tests/benchmark_parity.py`: SANCTUM manifest reconciliation; benchmark-only per-process manifest override support in the harness.
- `tests/verify_nulltrix.py`: exact object identity, no-helper execution counters, routing sovereignty and resident execution-path coverage.
- `tests/verify_roi_compositor.py`: packed-vs-legacy parity evidence added (not yet executed in this pass).
- `tests/benchmark_nulltrix.py`: new matched baseline/optimized real-inference harness.
- Canonical `vendor/` topology and SANCTUM bytes as described above.

## Current governance assessment

**Qualification incomplete.** Local focused regressions and the first real-inference matrix are promising, but NULLTRIX II is not private-candidate eligible yet. Outstanding evidence includes repeated benchmark trials, 1080p runs, GUI/provenance transitions, endurance, publication verification, broader release gates and qualification of any active-profile optimization beyond the mixed eye-effect guard.
