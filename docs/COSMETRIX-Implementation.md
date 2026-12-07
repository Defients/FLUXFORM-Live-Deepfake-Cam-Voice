# COSMETRIX Implementation Report

Generated: 2026-12-01  
Workspace: `<FLUXFORM-ROOT>`  
Checkpoint: `recovery/cosmetrix-pre-20261201T010801Z`

## 1. Reconnaissance summary

FLUXFORM is a portable Windows application split between:

- a C#/.NET WinForms shell (`src/`) responsible for workspaces, profiles, preferences, virtual-camera/output handling and frame acceptance policy;
- a private Python/CUDA worker (`runtime/python.exe engine/portal_worker.py`) responsible for capture, face detection, DOT/SimSwap, GPEN/FLUXREFINE, NEOTRIX, PHILTRIX, LIPTRIX and OCULATRIX processing;
- a four-slot shared-memory BGR transport with structured JPEG fallback, revision/generation/avatar provenance and freshness validation.

The replace-mode worker does not use vendor code in place. `engine/heartlink.py` verifies pinned DOT and FLUXREFINE RC3 inputs, copies them into a temporary audited staging tree, applies exact-string compatibility patches and imports the staged pipeline.

The decisive tracking fact is that the pipeline already produces final-frame 468-point facial geometry. NEOTRIX updates its point array through post-composite geometric warps, and `neotrix.finish()` does not invalidate that coordinate space. COSMETRIX therefore does not run a second face-mesh inference.

## 2. Architecture

COSMETRIX is implemented as an independent, non-destructive final-frame compositing layer in `engine/cosmetrix.py`.

Pipeline order:

`camera → detection/alignment → SimSwap → crop GPEN/FLUXREFINE → OCULATRIX/PHILTRIX/LIPTRIX → NEOTRIX geometry/appearance → COSMETRIX → transport publication`

Design properties:

- uses the already-computed final 468-point landmark array;
- renders locally in bounded facial regions rather than full-frame passes;
- preserves mouth interior/teeth and eye aperture regions through protected masks;
- uses luminance-aware and texture-preserving color compositing rather than flat full-face overlays;
- uses confidence-aware rendering and a short recovery envelope;
- drops cosmetic gain immediately when tracking confidence falls;
- returns the identical frame object and performs no mask allocation when disabled;
- reports timing, render counts, bypass counts, confidence, effect names and errors in telemetry;
- introduces no new production runtime dependency.

### Standalone camera-only mode

`cosmetrix_identity_swap=false` is an explicit camera-only makeup mode. It does not claim SimSwap provenance. The transport marks accepted frames with the new camera passthrough provenance bit, the current avatar generation and monotonic sequence/freshness metadata. The C# bridge rejects camera provenance when the GUI is in ordinary replace mode and accepts it only when the active profile explicitly requests camera-only makeup.

When identity swap is enabled, the original replace-mode provenance contract is unchanged: raw or unverified camera frames are not accepted.

## 3. Configuration schema and migration

`engine/parameter_registry.json` now contains 149 parameters, including 65 COSMETRIX parameters. Built-in looks are Bare, Natural, Soft Glam, Full Glam, E-Girl, Gothic, Androgynous, Editorial and CosmoTech.

The existing appearance-profile schema remains backward compatible:

- schema v1 and v2 profile files load through the existing strict parser;
- missing COSMETRIX keys resolve to registry neutrals;
- COSMETRIX neutral is disabled;
- saving writes schema v2 with the complete versioned parameter set;
- malformed types, duplicate keys, unsupported parameters, invalid enum values and invalid colors are rejected.

Independent cosmetic looks use a separate JSON document:

- `schema_version: 1`
- `kind: fluxform-cosmetrix-look`
- a `values` object restricted to known COSMETRIX parameter ids
- atomic export with sibling backup
- malformed, unsupported or out-of-range values rejected without partial application

## 4. Implemented cosmetic functionality

### Implemented and automatically verified

- master bypass identity;
- localized lipstick with mouth-cavity exclusion;
- blush with placement/spread/feathering/asymmetry controls;
- foundation with texture preservation and finish controls;
- redness reduction;
- invalid tracking bypass;
- steady-state temporal stability for unchanged geometry;
- speech-articulation cavity exclusion in the deterministic fixture;
- end-to-end operation with face swap enabled;
- end-to-end operation in explicit camera-only mode;
- command propagation through the real pinned CUDA worker;
- final-geometry alignment using pipeline landmarks;
- telemetry exposure.

### Implemented but requiring broader manual visual validation

- concealer;
- contour;
- highlight;
- lip liner;
- gradient lip color;
- gloss/matte/satin finish approximations;
- eyeshadow;
- eyeliner;
- eyebrow definition;
- deterministic creative freckles;
- visual naturalness across real skin tones, lighting, pose and camera noise.

### Partially implemented

- Makeup workspace preset management: built-in presets, cosmetic-only reset, import and export are implemented; in-app save/rename/duplicate/delete of custom preset library entries is not complete.
- Before/after comparison: live cosmetic comparison is available through the master Makeup toggle, and the Studio output menu provides a split raw-input/transformed-preview comparison for the whole pipeline. A cosmetic-specific split-screen or frozen-frame comparison is not implemented.
- Performance optimization: correct bounded-ROI CPU implementation is present, but advanced cosmetics do not yet meet the aspirational ~2 ms target.
- Temporal validation: deterministic fixture tests pass; broad live speech/blink/rotation/occlusion validation on physical camera footage remains incomplete.

### Deferred or not implemented

- eyelash enhancement;
- metallic pigments beyond simple creative color/opacity controls;
- decorative tattoo/mark editor;
- neural cosmetic segmentation or relighting;
- adaptive quality scaling;
- per-frame GPU-resident COSMETRIX implementation.

## 5. GUI integration

A dedicated **Makeup** workspace has been added to the PRISMATIX/CORRUPTURE navigation. It provides:

- master Makeup toggle;
- explicit Identity Swap mode toggle;
- built-in look selector;
- cosmetic reset;
- cosmetic-only import/export;
- collapsible Complexion, Lips and Eyes sections;
- per-effect toggles, sliders, numeric editing, enum controls, color swatches and color-picker entry;
- modified-state reset/favorite controls inherited from the refinement-control system;
- a central Makeup design surface showing pipeline mode, active effect count, tracking behavior and preset selection.

COSMETRIX controls are excluded from the ordinary Refinement sections to avoid duplicating the dedicated workspace. They remain part of the same appearance profile state and hot-reload through the existing live command channel.

## 6. Validation evidence

Direct renderer regression: `tests/verify_cosmetrix.py` — pass.

Validated checks include:

- 65 registry parameters;
- neutral master disabled;
- complete look presets;
- disabled bypass object identity;
- vermilion pixel change;
- zero measured mouth-cavity change;
- zero far-field change;
- cheek/forehead effect localization;
- eye aperture protection;
- invalid tracking unchanged;
- steady-state temporal stability (`delta 0.00001` in the deterministic fixture);
- zero cavity leakage across seven speech-articulation steps;
- renderer error state clear.

Full pinned-pipeline integration: `tests/verify_cosmetrix_integration.py` — pass in both modes.

Face-swap integration evidence:

- 420 transmitted replay frames;
- revisions `{1,2}` observed;
- face-region pixel delta `8.335`;
- 309 rendered COSMETRIX frames;
- confidence `1.0`;
- effects: foundation, blush, lip color;
- no command rejection or renderer error;
- controlled captures:
  - `tests/generated/cosmetrix-integration-before-swap.png`
  - `tests/generated/cosmetrix-integration-after-swap.png`

Camera-only integration evidence:

- 782 transmitted replay frames;
- revisions `{1,2}` observed;
- face-region pixel delta `12.825`;
- 650 rendered COSMETRIX frames;
- confidence `1.0`;
- effects: foundation, blush, lip color;
- explicit `camera_only: true` mode;
- no command rejection or renderer error.

GUI smoke validation: portable `FLUXFORM.exe --test` — pass, including profile validation, schema round trip, black startup output, transform/recovery, apply blackout behavior, stop blackout and relaunch.

Registry verification: `tests/verify_registry.py` — 244 checks, 0 failed.

## 7. Performance evidence

Measurements are explicit and must not be read as proof that the aspirational target has been met.

- Disabled/inactive COSMETRIX in a pinned-pipeline smoke run: approximately `0.006 ms` mean, `0.009 ms` p95.
- Face-swap integration with foundation+blush+lipstick: approximately `6.68 ms` mean, `8.11 ms` p95 in the final capture run; an earlier run measured `5.73 ms` mean, `7.19 ms` p95.
- Camera-only integration with the same foundational set: approximately `7.02 ms` mean, `9.05 ms` p95.
- Direct advanced-all renderer regression fixture: approximately `11.2 ms` mean, `13.6 ms` p95.

GPU/CUDA experimentation showed that transfer synchronization dominated small CPU-resident cosmetic operations; a split CPU/GPU implementation was therefore not justified. The current implementation favors correctness and locality over benchmark inflation. Further optimization is required before claiming the ~2 ms foundational-cosmetics target.

## 8. Visual review

Controlled replay captures demonstrate correct anatomical attachment: lipstick follows the transformed mouth, blush remains on cheeks, foundation covers the facial oval and teeth/eye apertures are not broadly flooded. The integration test uses intentionally strong colors/intensities, so the captured look is deliberately obvious and not a representation of the default Natural preset.

Automated tests do not establish beauty or realism. The current stylized replay imagery shows visible circular blush structure and strong lipstick saturation at high test settings. Production visual acceptance still requires controlled inspection on diverse authorized real-camera footage, skin tones, lighting, facial hair, pose, expressions and glasses/occlusion cases.

## 9. Privacy and redistribution

- COSMETRIX is local CPU/OpenCV/NumPy rendering.
- No cloud service, account, subscription, watermark or telemetry upload was added.
- No facial frames are transmitted by the feature.
- No new third-party production dependency was introduced.
- Existing vendor hash-pinning and temporary staged execution are preserved.
- Camera-only makeup is explicit user configuration and is documented in the GUI privacy copy.

## 10. Portable packaging

`Build.ps1` now includes `src/MakeupWorkspace.cs` and copies `engine/cosmetrix.py` into the application payload. Portable payload copying is content-manifested by the existing packaging system.

A portable candidate build was produced under `artifacts/candidates/`; final validation of the exact final candidate must be read from the newest `tests/generated/cosmetrix-portable-build-final.log` and candidate metadata before release. Do not treat an older manually updated `dist/PORTABLE` tree as the authoritative release artifact.

## 11. Rollback

The pre-COSMETRIX filesystem checkpoint is:

`recovery/cosmetrix-pre-20261201T010801Z`

Rollback procedure:

1. Stop FLUXFORM and all Python worker processes.
2. Copy the checkpointed versions of `engine/`, `src/`, `Build.ps1`, `tests/` and profile/packaging files back over the workspace.
3. Rebuild with `powershell -NoProfile -ExecutionPolicy Bypass -File Build.ps1`.
4. Build a fresh portable candidate rather than reusing a mutated portable tree.
5. Run `tests/validate_release.py` against the rollback candidate.

Because this workspace is not git-managed, do not attempt git rollback.

## 12. Known limitations and release recommendation

COSMETRIX is a functioning integrated foundation, not yet a fully production-validated cosmetic suite.

Blocking or high-priority work before commercial release:

1. optimize foundational cosmetics toward the ~2 ms target or document a revised supported-performance target;
2. perform controlled real-camera visual validation across diverse subjects and lighting;
3. validate live speech, blinking, occlusion, rapid movement, tracking loss/reconnect and moderate head rotation;
4. complete in-app custom look library management;
5. implement a dedicated before/after comparison if required by product design;
6. validate morphology/restoration combinations beyond the neutral/mostly-neutral integration matrix;
7. run the complete updated release-validation matrix on the final candidate and resolve or explicitly waive the pre-existing `alpha3` baseline failure.

The pre-existing `alpha3` release-validation failure existed before COSMETRIX. It must remain tracked as a baseline defect and must not be represented as a COSMETRIX validation result unless independently fixed and retested.
