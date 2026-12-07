# FLUX//HYBRATRIX — BEYOND FORM: design and integration record

HYBRATRIX is the fourth module in Studio's **Your look** inspector, beside
Face source, Refinement and Makeup. It controls two different planes that must
never be conflated:

1. **Hardware control** — real driver properties of the physical capture
   device (exposure, gain, white balance, focus, zoom, sharpness, backlight).
   Writes go to the device and persist in the device. Identity switches and
   Director cues never produce hardware writes.
2. **Software lighting** — a reversible full-frame treatment (brightness /
   warmth / contrast) applied inside the FLUXFORM pipeline, persisted with the
   visual identity, with its own bypass and a momentary Compare.

## How frames and commands actually travel (traced 2026-12-06)

- The GUI (`src/Engine.cs`) spawns `runtime/python.exe engine/portal_worker.py`
  in mode `replace`. That one worker process stages the hash-pinned RC3 tree,
  opens the camera through CAMTRIX (`vendor/dot/src/dot/camtrix/`) and runs the
  whole DOT pipeline in-process. **The worker owns the open camera handle.**
- Capture backend order is `auto`: MSMF first, DirectShow fallback. MSMF holds
  `IMFMediaSource` (`MediaReader.source`); DirectShow holds the capture filter
  (`DirectReader.filter`). Both interface objects answer the standard property
  interfaces (verified empirically on Brio 1080p + EMEET SmartCam S600).
- Commands flow GUI→worker as JSON lines on stdin:
  `{revision, kind: soft|barrier, geometry, output_policy, gpen, avatar,
  avatar_generation, blemish_action, camera_bypass}` validated by a fixed
  whitelist in `portal_worker.py Commands.parse` plus `engine/registry.py`.
  Appearance state is one revisioned stream; the worker drops in-flight frames
  rendered under superseded revisions.
- Events flow worker→GUI binary-framed `<BII` (kind, revision, length):
  1 legacy jpeg · 2 state · 3 error · 4 telemetry · 5 discovery/caps ·
  6 shm frame · 7 jpeg frame v2 · 8 command ack.
- The finished frame exists in `heartlink.Bridge.offer()` after COSMETRIX and
  privacy validation; `publish_frame()` hands it to the encode thread which
  serves **both** the Studio preview and the clean output from the same
  published frame. Lighting inserted at the publish boundary therefore reaches
  preview, transformed screenshots and clean output identically.
- GUI appearance state lives in one `geometry` dictionary keyed by
  `engine/parameter_registry.json` ids. Undo is per-key with 850 ms coalescing
  plus snapshot entries for atomic multi-parameter edits. Identity documents
  store `appearance.values` overlaid on the neutral table, so **older
  identities load new HYBRATRIX keys at neutral automatically**.
- CAMTRIX `controls.py` already speaks `IAMCameraControl` /
  `IAMVideoProcAmp` semantics on a COM object: GetRange + Get/Set with
  auto/manual flags. Verified live: independent DirectShow binding of both
  physical cameras succeeds without streaming and property writes confirm by
  readback (probe evidence in `artifacts/hybratrix/baseline/`).

## Key decisions

- **Lighting position:** end of `Bridge.offer()` immediately before
  `publish_frame`, applied to the final composited frame — full-frame scope,
  declared as such in the UI. Never applied to Ctrl+B manual-camera comparison
  frames. Produces a new array (never mutates the raw mailbox frame).
  Implemented as one fused per-channel 256-entry LUT, skipped entirely at
  neutral or bypass (zero cost).
- **Lighting parameters** are ordinary registry parameters
  (`hybratrix_lighting_enabled`, `hybratrix_brightness`, `hybratrix_warmth`,
  `hybratrix_contrast`) so undo, identity persistence, legacy-load neutrality,
  and the debounced soft-revision engine path come for free. Presets
  (Neutral / Soft Studio / Warm Studio) are registry table presets applied as
  one undoable edit, with honest Custom detection.
- **Compare** is a momentary non-persisted command-stream field
  (`lighting_bypass`, parallel to `camera_bypass`) — press sends true, release
  or focus loss sends false. It bypasses only HYBRATRIX lighting.
- **Camera control is NOT part of the revisioned appearance stream.**
  Appearance revisions invalidate in-flight frames; hardware writes must never
  do that. Control operations travel as `kind: "camera_control"` command lines
  without a revision, execute on a serialized executor, and report back on the
  new event kind 9 with caller-chosen `op_id` correlation.
- **Owner-handle preference:** when the control target is the device the live
  session is capturing, commands execute inside the engine worker on the same
  COM object the capture path uses (msmf source or dshow filter), exposed by a
  Camera instrumentation wrapper installed in the staged tree (composition-
  safe with the replay `camera_factory` used by test harnesses). Otherwise the
  GUI spawns a `camera-control` helper worker that binds the target's
  DirectShow filter without streaming. One python core
  (`engine/hybratrix.py`) serves both paths; independent access is verified by
  actually binding before the UI offers it.
- **Device identity** is the CAMTRIX `cam-` hash of the normalized PnP path —
  already stable across backends and reconnects. Writes are only ever
  dispatched to a live registration for that identity; disconnecting or
  switching invalidates the registration and discards queued writes.
- **AutoTUNE** samples the frame mailbox inside the engine worker (the same
  frames the pipeline sees), analyses highlight clipping, shadow compression
  and brightness stability, and proposes bounded manual adjustments. With a
  virtual or unverified chain it stays advisory. Trials snapshot first, write,
  settle, measure — including delivered capture cadence — and the user keeps
  or reverts.

## Extension point for future software effects

Lighting is the first HYBRATRIX software effect. A future effect (hair
recolor, background treatment, tracked markings) declares:

1. registry parameters under subsystem `hybratrix` (or a new subsystem) with
   neutral values that mean "no effect" — persistence, undo, legacy loads and
   the authoring harness follow automatically;
2. a processing stage in `engine/hybratrix.py` with a pure function
   `params -> frame -> frame` and a cheap `is_neutral(params)` test — neutral
   or bypassed effects must cost exactly nothing;
3. a position in `HYBRATRIX_STAGE_ORDER` inside `Bridge.offer()` — stages run
   in declared order after validation, before `publish_frame`;
4. its own bypass semantics: one module-level lighting bypass exists; effects
   with independent meaning get their own boolean parameter;
5. deterministic evidence: a fixed-input frame through the stage proving
   neutral parity and observable active change, wired into
   `tests/verify_hybratrix.py`.

## Implementation status (2026-12-06, in progress)

Implemented and verified in the development tree:

- `engine/hybratrix.py`: UVC property discovery (IAMCameraControl / IAMVideoProcAmp
  semantics), readback-verified writes with per-property confirmed / clamped /
  rejected / unsupported status, property-by-property snapshot and restore,
  driver defaults, a serialized coalescing `ControlExecutor` with stale-target
  rejection, bounded AutoTUNE statistics with the bright-lamp counterexample, and
  the fused-LUT software lighting (native cv2 LUT ~1 ms at 720p).
- Registry: four `hybratrix_*` parameters (`hybratrix_lighting_enabled`,
  `hybratrix_brightness`, `hybratrix_warmth`, `hybratrix_contrast`) in tab
  `Appearance`, group `HYBRATRIX Lighting`, plus Neutral / Soft Studio /
  Warm Studio presets. Placed under the existing tab on purpose: the registry
  verifier pins the tab set and the C# GUI only renders Eyes/Lips/Skin groups.
- `engine/heartlink.py`: lighting applied once per published frame after privacy
  validation and provenance (never to manual-camera comparison frames); neutral,
  disabled and Compare states return the same frame object; `lighting_bypass`
  command field (momentary Compare); `hybratrix_lighting` stage telemetry.
- `tests/verify_hybratrix.py`: 31/31 deterministic checks (simulated, labelled).
- Regressions: `verify_registry.py` 257/257 (count pin moved 151 to 155),
  `verify_shm_protocol.py` 71/71, `verify_dependency_sync.py` pass, dev build
  `dist/HEARTLINK/FLUXFORM/FLUXFORM.exe` compiles.

Hardware findings from read-only and single-write probes (Brio 1080p, EMEET S600):

- Both physical cameras bind through an independent DirectShow filter without
  streaming, and expose exposure/white balance/gain/focus-class properties
  with ranges and auto flags. Virtual feeds (Snap Camera, SplitCam, Camo)
  expose no control interfaces, so they cannot be controlled directly.
- Manual exposure write on Brio read back exactly and set the manual flag.
- **Restoration finding:** on the Brio, switching exposure back to auto keeps
  the last manual underlying value. A restore must therefore write manual
  first and re-engage auto second. `restore()` implements that order.
- Side effect of my own first probe: the Brio was left at underlying -7 (auto).
  Repaired by `tests/generated/repair_brio_exposure.py` back to the original
  -5 / auto state and verified.

Not yet implemented (remaining work, do not treat as done):

- C# inspector row, HYBRATRIX editor page, Camera/AutoTUNE/Lighting UI, Compare
  key binding, and the Studio tour/visual-audit coverage.
- Worker command routing for `camera_control` ops and the camera-control helper
  process; in-pipeline AutoTUNE frame sampler; property-page interop.
- Per-device hardware preset store.
- Identity save/load of lighting is inherited from the appearance table
  (all registry parameters persist there) but is not yet verified in the GUI.
- Known pre-existing blocker: `FLUXFORM.exe --authoring-test` exits with code 2
  at `ValidateCameraTips` (a popup `Show` on a disposed form). The pre-change
  `artifacts/prismatix6-build` binary fails identically in this session, so the
  cause is environmental or pre-existing, not HYBRATRIX.

## Studio surface (added 2026-12-06)

- Fourth Your look module **HYBRATRIX** below Makeup, a `LookPillar` of kind
  `Hybratrix` with its own motif and accent. It shows the plain-language state
  (e.g. `Custom · 35%`, `Neutral`, `Bypassed`), a lighting toggle, and opens the
  editor. The Studio allocator is now explicit about four modules.
- Editor page `HYBRATRIX` (`src/HybratrixWorkspace.cs`) as the fourth Edit look
  tab: scope statement, Neutral / Soft Studio / Warm Studio presets applied as one
  undoable edit, the lighting toggle and three bound sliders, and a momentary
  **Hold to compare** control (mouse, Space or Enter; release or focus loss
  restores). Compare is enabled only with a running engine and sends
  `lighting_bypass` through the revisioned command stream.
- Verified visually in the real app (visual audit): Studio at 1440x860 and
  compact 1180x720, and the editor in neutral and Warm-Studio states. Captures are
  in `artifacts/hybratrix/visual*/`.
- Camera hardware controls are intentionally not offered in this surface yet.
- Concurrent change noticed: `Prismatix.cs` / `StudioSurface.cs` were refactored
  to `LookPillar` / `LookPillarKind` during this work. The Hybratrix kind was added
  additively (enum member, accent, motif). Review that refactor together.

## Camera control helper (added 2026-12-06)

- `engine/portal_worker.py camera-control --source <dot src> --device <cam-id> --backend dshow`
  binds one DirectShow endpoint without streaming and serves JSON ops from stdin
  (`enumerate`, `snapshot`, `set`, `restore`, `defaults`, `cancel`, `{"stop": true}`).
  Every result is emitted as wire event kind 9 correlated by `op_id`. The device is
  fixed for the process lifetime, so an op naming another device returns `stale`
  and writes nothing.
- Hardware evidence (Brio 1080p, `artifacts/hybratrix/evidence/helper-session-brio.txt`):
  discovery; manual exposure write confirmed by readback (-7, flags manual);
  restore to the original manual value; re-engage auto; stale-target refusal.
  Final state equals the original (-5, auto).
- Limitation found: on this driver the underlying manual exposure value is not
  observable while automatic mode is engaged. A snapshot taken in auto restores
  the mode and the reported value, not necessarily the hidden manual value.
  Restore therefore reports partial restoration; this must be surfaced in the UI.
- Not yet done: the GUI event-9 consumer, the Camera section UI, owner-handle
  control inside the running engine, and the "Open device settings" dialog.

## Camera section in the GUI (added 2026-12-06)

- `src/HybratrixCamera.cs`: `CameraControlSession` runs one `camera-control`
  helper per physical endpoint, reads wire kind 9 on a background thread and
  marshals to the UI. Callbacks from a superseded session are ignored.
- Editor order: Camera (video input, camera being adjusted, read controls,
  per-control auto/manual toggle and sliders, restore previous, driver defaults,
  status) then Lighting.
- Opening the section performs discovery only. Writes happen on control
  release, and each result is shown with its read-back, clamp or rejection.
- Refused while the running camera owns the same physical device. A virtual feed
  (Snap, Camo, replay) keeps running; the target is chosen separately.
- Closing Studio disposes the helper, which discards pending writes.
- Verified: build compiles; offline visual audit renders the Camera section in the
  "no physical camera" state (`artifacts/hybratrix/visual/edit-hybratrix.png`).
  Helper protocol verified end to end on the Brio via
  `artifacts/hybratrix/evidence/helper-session-brio.txt`.
- Not yet verified: clicking through the physical Camera section in the running
  GUI (WinForms is not drivable from the browser tools; needs manual or UI-automation
  run), and the event-kind-9 rendering with a live physical device.
- Not yet persisted: the camera-being-adjusted choice across launches, and
  per-device hardware presets.

## Partial-restore messaging (added 2026-12-06)

- When the recorded snapshot contains any automatic-mode control, the Camera
  section states that Restore returns mode and reported value but may not return a
  hidden manual value under automatic exposure.
- Verified by compiling into `artifacts/hybratrix/build-verify/` (log:
  `artifacts/hybratrix/evidence/build-verify.log`). The main dev build
  `dist/HEARTLINK/FLUXFORM/FLUXFORM.exe` could not be replaced because a running
  FLUXFORM session held it open; rebuild after closing that session.

## Rebuild, SPECTRIX and AutoTUNE (added 2026-12-06)

- Main build rebuilt after the running session closed. Verified: authoring test
  (25 cases), PRISMATIX invariants (94/94), SPECTRIX Python suite (52/52),
  SPECTRIX audit (exit 0 after adding non-spatial HYBRATRIX rows), visual audit.
  HYBRATRIX deterministic suite: 35/35.
- `engine/spectrix_influence.json`: the four HYBRATRIX parameters are classified
  `non-spatial` with no regions, since lighting is a whole-frame treatment.
- Camera target is persisted in preferences as optional `hardware_target`
  (validated `cam-` id; older files load without it).
- AutoTUNE (`src/HybratrixAutotune.cs`, `engine/hybratrix.py`, helper `sample` op):
  - Analyze samples about 3 s from a short-lived capture graph on the physical
    camera's own input (not a processed virtual feed); the control binding
    stays unstreamed otherwise. Analysis writes nothing.
  - Findings are plain language, with clipping/crush/instability rules and the
    bright-lamp counterexample. Proposals name the property and value.
  - Try adjustment: snapshots the current value and auto mode, writes once,
    re-samples, reports readback and a before/after comparison including
    delivered fps and a tradeoff warning. Keep or Revert. Revert restores
    manual before auto.
  - Releasing the device (target change, Studio close) reverts an unconfirmed
    trial first and waits up to 4 s for confirmation. A disconnect during a trial
    is reported and the value is not assumed.
  - Capture-start failures are reported as "another application may own the
    physical input" and nothing is written.
- Verified in software: 35/35 deterministic checks, including cadence measurement
  and cancellation, and no writes from analysis.
- **Blocked on hardware:** on this machine both physical cameras (Brio 1080p and
  EMEET S600) fail to start streaming through DirectShow
  (`IMediaControl::Run`, 0x800705AA) and through MSMF (`ReadSample`, 0xC00D3704),
  while the camera services are running, privacy permits access, and devices
  report OK. Camo Studio (running since 09:52) and Snap Camera are active. The
  likely cause is Camo or another application holding the physical inputs. This
  was not confirmed and no applications were stopped. Physical AutoTUNE, trial,
  readback and revert remain unverified until the input is free.

## Write deferral and device settings dialog (added 2026-12-06)

- Committed hardware changes (slider release or Enter, auto/manual toggle) are
  held 350 ms before the write is sent; further commits restart the delay and
  merge into a single multi-property `set`.  Releasing the device discards
  pending writes, so a queued change can never reach another camera.
- AutoTUNE trials and "Open device settings" flush pending writes first, then
  run their explicit actions immediately.
- `src/HybratrixCamera.cs` "Open device settings" (smaller secondary button)
  asks the helper to show the driver's own property sheet via
  `OleCreatePropertyFrame`, parented to the FLUXFORM window.  The helper binds a
  second, non-streaming instance of the endpoint on the executor's worker
  thread so the dialog lives in a correct STA; the modal call returns when the
  user closes the sheet and the GUI refreshes values via enumerate.  Manual
  controls are locked while the dialog is open; a driver without a page gets an
  honest "does not provide its own settings window".
- New ops: `property_page` (`hwnd` field).  `hybratrix.property_pages` /
  `open_property_page`; `ControlExecutor.property_page` hook (default:
  unavailable) overridden by the camera-control helper.
- Verified: Python compiles, verify build compiles, deterministic suite 35/35.
  Main `dist` output was locked by a running session at build time; rebuild
  pending once it closes.  Not yet verified on hardware: the dialog itself
  opening on the Brio (physical streaming remains blocked by the Camo/Snap
  session hold).

## Blemish mark loss — diagnosed and fixed (added 2026-12-06)

Report: "blemishes are not saving marks."  Two distinct causes found.

1. **Insert-side coalesce dropped actions.**  `Commands.read()` replaced
   `pending[-1]` with the next soft revision unconditionally, so a queued
   `blemish_action` was lost if another soft revision landed before the next
   frame drain.  The drain guard only protected between boundaries.  Fixed via
   `Commands._enqueue`: action commands never replace and are never replaced.
   Regression checks added to `tests/verify_shm_protocol.py` (now 74/74).
2. **GUI/engine gate mismatch.**  The engine drains marks only while
   `cosmetrix_enabled` (Makeup master) AND `complexion_blemish_enabled` AND mode
   is hybrid or manual — but `BlemishManualCapable` only checked the blemish
   flag, so marking could be armed while the engine silently queued forever.
   The GUI now mirrors the engine gate, the tooltip names both enables, and
   `queue_blemish_action` reports "mark queued: enable the Makeup master and
   blemish removal to apply it" via `derma_last_action` telemetry.

Verified: `verify_dermatrix_integration.py` (mark → save → persistence → clear)
passed unchanged; save path `settings/blemish-targets.json` intact;
verify_shm_protocol 74/74; build green.  Note: every bundled GENESIS identity
ships with `cosmetrix_enabled=false`, `complexion_blemish_enabled=false` — on
those identities marking is correctly unavailable until the user enables both.
