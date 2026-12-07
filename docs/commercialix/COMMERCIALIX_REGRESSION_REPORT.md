# COMMERCIALIX Regression Validation Report

Date basis: 2026-11-30 working session. This report distinguishes completed evidence from incomplete validation.

## Build verification

Command: `powershell -NoProfile -ExecutionPolicy Bypass -File Build.ps1 -Destination tests/generated/commercialix-build-check`

Result: **PASS**. `FLUXFORM.exe` was produced. One pre-existing warning remains: `StatusInstrument.Capture` hides `Control.Capture` in `src/DesignSystem.cs`.

Python syntax checks:

- `engine/heartlink.py`: PASS with portable Python `py_compile`
- `packaging/build_portable.py`: PASS
- `packaging/generate_commercialix_sbom.py`: PASS

## Fresh pre-change validation matrix snapshot

Runner: `tests/run_b3_validation.py --exe dist/HEARTLINK/FLUXFORM/FLUXFORM.exe --prefix commercialix-baseline` (or equivalent invocation used in the session)

| Step | Result | Notes |
|---|---|---|
| registry | PASS | rc=0 |
| shm protocol | FAIL / environment | Host Python lacked NumPy; not evidence of production SHM failure because embedded-runtime SHM paths passed elsewhere. |
| ROI compositor | PASS | rc=0 |
| basic GUI test | PASS | rc=0 |
| alpha1 | PASS | rc=0 |
| alpha2 | FAIL / unresolved | rc=-1 and no result artifact; requires isolated diagnosis. |
| alpha3 | PASS | rc=0 |
| beta | FAIL / unresolved | Failed at “Diagnostics window disrupted the session”; requires timing/root-cause analysis. |
| heartlink GUI | PASS | rc=0; artifact written. |
| verify_heartlink | PASS | rc=0. |

These failures were present before the COMMERCIALIX code modifications in this pass and must not be silently treated as regressions caused by optimization. They still block release confidence.

## Post-change targeted validation

### Staged DOT lazy-import boundary

Change: `engine/heartlink.py` patches only the temporary staged DOT copy so alternate engines (`faceswap_cv2`, `fomm`) import lazily.

Validation: `tests/verify_heartlink.py` using the stripped portable-candidate runtime/source returned **rc=0** after approximately 26 seconds. The test exercised SimSwap/GPEN startup, replay transformation, telemetry and output generation. The stripped candidate lacked `dlib`, `face_alignment`, `numba` and `llvmlite`, proving production startup no longer depends on those packages.

Important negative controls performed during pruning:

- Removing `torch/testing` caused torch import failure; it was restored and removed from pruning rules.
- Removing whole MediaPipe module folders caused import failures; surgical asset pruning was substituted.
- Removing `scipy` caused skimage import failure; scipy remains required for now.

### Portable integrity check

The stripped candidate `portable-check` initially returned rc=0 before later surgical restorations. It must be rerun against the final rebuilt tree; do not treat the earlier result as final candidate validation.

## Known unresolved test issues

1. `alpha2` abnormal termination/no artifact.
2. `beta` diagnostics-window session disruption assertion.
3. Physical camera access can fail with Windows error `0x80070005` depending on privacy/ownership state.
4. OBS/virtual-camera receiving-side parity and sustained physical-camera operation remain external interactive validation items.

## Regression disposition

No evidence currently shows that the lazy-import or packaging-prune changes degrade the production SimSwap path. However, full-matrix validation of a rebuilt portable tree is outstanding. The known alpha2/beta failures block any release claim regardless of cause.
