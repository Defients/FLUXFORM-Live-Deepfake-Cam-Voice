# OPERATION PRISMATIX — Phase 0 Reconciliation Report

Date: 2026-11-30  
Observed source identity: FLUXFORM PORTAL `0.3.0-b2`  
Workspace: `<FLUXFORM-ROOT>`

## 1. Repository and rollback state

- The workspace is **not a Git repository**; no commit graph or authoritative uncommitted-change inventory exists.
- A source-level rollback checkpoint was created at `recovery/prismatix-pre-0.3.0-b2/` before modification. It contains `src`, `engine`, core tests, build scripts, profiles, settings, packaging scripts and validation documentation.
- Existing last-known-good trees also remain under `recovery/0.2.0-heartlink-*` and `recovery/0.3.0-a1..a3-lkg/`.
- `src/Portal.cs` reports `0.3.0-b2`, while `src/Assembly.cs` still reports `0.2.0-heartlink`. This version-metadata mismatch is a pre-existing defect to correct during PRISMATIX.
- The full portable runtime exists at `dist/PORTABLE/FLUXFORM` (about 5.7 GiB uncompressed), including private Python/CUDA, DOT, FLUXREFINE RC3, models, assets, diagnostics and settings.
- `dist/HEARTLINK/FLUXFORM` is only the small GUI/engine staging tree, not the complete portable application.

## 2. Runtime architecture and ownership boundaries

| Layer | Current owner | Evidence |
|---|---|---|
| Application shell / preview / controls | C# .NET Framework WinForms in `src/` | Built directly by `Build.ps1` using `csc.exe`; no project file or external GUI framework |
| Transformation runtime | Python worker in `engine/portal_worker.py` and `engine/heartlink.py` | Separate process; uses bundled DOT/FLUXREFINE/CUDA runtime |
| GUI ↔ worker transport | Binary stdout protocol plus shared-memory ring | `src/Engine.cs`, `src/ShmTransport.cs`, `engine/shm_transport.py` |
| Clean output | Dedicated STA WinForms thread | `src/CleanOutput.cs`; engine reader feeds it directly, bypassing Portal UI-thread congestion |
| Profile schema / validation | `src/Profiles.cs` plus shared `engine/parameter_registry.json` | Strict schema v1/v2 parser, atomic replacement, backup retention |
| Parameter registry | Shared JSON registry consumed by C# and Python | 84 parameters: 23 Appearance, 37 Eyes, 12 Lips, 12 Skin |
| Capture/device enumeration | Worker modes `discover` and `caps` | `src/Settings.cs`, `engine/heartlink.py` |
| Portable validation/repair | `src/Portable.cs`, `engine/portable_runtime.py` | Automatic startup validation and local repair payload |
| Packaging | `Build.ps1`, `Build-Portable.ps1`, `packaging/build_portable.py` | Produces portable tree and ZIP |

## 3. Implemented user-facing functionality inventory

Currently implemented and therefore protected against regression:

- Physical/virtual camera discovery, backend selection and advertised-mode query.
- Requested capture width/height/FPS presets and custom capture dimensions.
- Synthetic demonstration mode.
- SimSwap replacement through the audited RC3 pipeline.
- GPEN-256 blend with two-decimal live adjustment.
- NEOTRIX geometry, complexion, Pose Guard, stage selection and midline alignment.
- OCULATRIX eye controls and presets.
- PHILTRIX, LIPTRIX, crease smoothing, FLUXSHADOW and color-match controls.
- Live soft appearance revisions plus optional strict blackout barrier.
- Live avatar hot-swap with privacy barrier and generation validation.
- Atomic profile save/load/import/export/duplicate/rename/delete/revert/recovery draft.
- Schema v1 compatibility and schema v2 exact round-trip persistence.
- Semantic UNLEASHED profile import.
- Clean Output window on a dedicated STA thread, fullscreen toggle, black fail-closed states and bounded continuity hold.
- Strict/Balanced/Continuity output policies.
- Scheduler priority/affinity profiles and compositor full/ROI modes.
- Detailed telemetry/effective-configuration/session-diagnostics export.
- Portable runtime validation, repair, diagnostics access and development path overrides.
- Portable ZIP/tree packaging.

Not currently implemented or not evidenced in the source:

- No original-camera frame is exposed to the GUI; therefore before/after, side-by-side or wipe comparison against the untransformed input cannot be implemented without a new frame pathway and is explicitly out of safe scope for this presentation-layer overhaul.
- No independent virtual camera driver is bundled; output integration is through the clean window/external receiver.
- DERMATRIX/TRACHEATRIX/LIMBTRIX/VOIDPLATE remain deferred engine stages, not hidden UI functionality to expose.
- No avatar gallery metadata model exists yet; only a single selected avatar path is persisted. Gallery metadata must therefore be additive and backward-compatible.

## 4. Current GUI structure and fragmentation

The existing shell is a fixed three-column WinForms table:

- 151 px navigation strip with twelve fragmented sections: Studio, Avatars, Appearance, Eyes, Skin, Lips, Camera, Profiles, Performance, Output, Advanced, About.
- Center preview with basic command buttons.
- 320 px scrolling right-hand control stack assembled imperatively for each page.
- Thin footer status line.

The underlying control inventory is registry-driven and functional, but visual composition, spacing, control ergonomics, state communication, empty states, typography and panel hierarchy are substantially below the CORRUPTURE II objective.

## 5. Engine/data-flow constraints relevant to the redesign

- Frame production and inference already occur outside the GUI thread.
- `Engine.Read()` receives worker packets on a background task.
- SHM frames are copied into a bounded pooled buffer; GUI display uses newest-frame-wins semantics.
- The Studio frame path schedules a coalesced UI refresh rather than uncontrolled per-frame form reconstruction.
- Clean Output receives frames directly from the engine reader thread and is independent of navigation/inspector state.
- Appearance edits are debounced through `applyClock` (140 ms); soft edits avoid blackout in replace mode.
- Barrier edits, avatar switches, errors, tracking expiry and shutdown intentionally clear output.
- The GUI redesign must preserve these boundaries and avoid rebuilding high-level workspace controls in response to frame arrivals.

## 6. Baseline validation and performance evidence

Fresh pre-modification evidence:

- `Build.ps1` compiled the untouched source successfully to `tests/generated/prismatix-baseline-dist/FLUXFORM.exe`.
- The internal `--test` synthetic validation passed.
- Result: preview ≈ **30.24 FPS**, clean output ≈ **30.43 FPS**, SHM transport, 12 passing cases.

Latest full pre-existing 0.3.0-b2 benchmark evidence (`tests/generated/b2-benchmark-parity.json`, three interleaved trials per configuration):

| Configuration | Median transformed FPS | Median display-age P95 | Median GUI CPU |
|---|---:|---:|---:|
| Stock UNLEASHED live replay | 12.29 | 200.1 ms | — |
| HEARTLINK engine upper bound | 12.23 | — | — |
| b2 JPEG balanced full | 14.37 | 198.3 ms | 1.86% |
| b2 SHM balanced full | 14.85 | 162.0 ms | 1.27% |
| b2 SHM accelerated full | 14.00 | 174.4 ms | 1.04% |
| b2 SHM UNLEASHED parity full | 12.45 | 192.2 ms | 1.23% |
| b2 SHM UNLEASHED parity ROI | 18.31 | 137.4 ms | 1.28% |
| b2 SHM 1080p30 balanced full | 12.82 | 200.2 ms | 1.51% |

The benchmark reported the parity target met. However, trial-to-trial variance is material; PRISMATIX acceptance must use repeated matched measurements and must not over-interpret one favorable run.

Known unresolved pre-existing validation limitation: the most recent 30-minute soak harness failed before producing GUI results with `gui config b2_soak_shm_balanced_full produced no result (rc=0)`. This is a harness/product integration issue to retest, not evidence of a measured throughput regression.

## 7. Hardware/environment constraints observed in prior reports

- CUDA model initialization and procedural SimSwap replay are validated on the local RTX 4060 Ti environment.
- Physical camera enumeration previously worked; one EMEET MSMF probe negotiated 1280×720 60 FPS NV12 and measured about 60 distinct capture FPS without a face present.
- Earlier physical access sometimes returned Windows `0x80070005`; camera privacy/ownership remains environment-sensitive.
- OBS receiving-side delivery and sustained physical-camera parity remain external interactive validations, not proven by synthetic replay.

## 8. Compatibility obligations for PRISMATIX

- Preserve the shared-parameter registry as the single source of truth.
- Preserve profile schema v1/v2 parsing, atomic writes, `.bak` recovery and unknown-field rejection semantics.
- Preserve preference XML version 1 compatibility while allowing additive optional UI preferences.
- Preserve validation entry points and legacy navigation names as aliases where automated suites exercise `Appearance`, `Eyes`, `Skin`, `Lips`, `Camera` and `Advanced`.
- Do not alter engine protocol semantics, frame provenance, output policy behavior, clean-output ownership or worker lifecycle as part of presentation work.
- Avoid new third-party UI dependencies. Use Windows-supplied Segoe UI/Consolas and locally drawn vector iconography so no new font/icon redistribution burden is introduced.

## 9. Implementation decision

PRISMATIX will remain on the existing **WinForms/.NET Framework** shell. A framework migration is not justified: the performance-critical architecture is already separated, the existing validation harness is deeply coupled to the current process model, and WinForms can support the required custom visual system without adding Electron/Chromium/WebView or a new runtime dependency.

The redesign will be implemented as a centralized CORRUPTURE II design system plus reusable custom controls, while retaining the engine-facing methods and validation-compatible behavior in `Portal` partial classes.
