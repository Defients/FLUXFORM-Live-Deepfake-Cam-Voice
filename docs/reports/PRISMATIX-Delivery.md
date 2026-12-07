# PRISMATIX Delivery Report — FLUXFORM PORTAL 0.3.0-b3

## 1. Scope

CORRUPTURE II presentation-layer overhaul of FLUXFORM PORTAL 0.3.0-b2. The .NET Framework
WinForms architecture, Python transformation worker, binary/shared-memory protocol, privacy
invariants, profile formats, and portable distribution model are unchanged. No framework
migration was performed or needed.

## 2. What was implemented

### CORRUPTURE II design system (`src/DesignSystem.cs`, new)
- Centralized token system: VOID/OBSIDIAN/CARBON/STRUCTURE surfaces, CORRUPT GOLD interaction
  accent, FLUX CYAN live/telemetry accent, RUPTURE violet transformation accent, SPECTRAL/MUTED
  typography, semantic success/warning/error/faint states, dim variants.
- Typography hierarchy: brand, heading, body, body-strong, small, small-strong, mono, mono-small
  (tabular-feel numerics for telemetry and precision values). System typefaces only — no new
  font licensing surface.
- Owner-drawn vector icon set (`FluxIcons`) — no external icon assets, no new licensing surface.
- Reusable components: `FluxButton` (primary/secondary/ghost/danger/accent/nav kinds with
  hover/pressed/disabled/selected states), `FluxToggle`, `FluxSlider` (center-origin fill for
  signed parameters), `FluxComboBox`, `FluxDropdown` (fully owner-drawn replacement for the
  unthemeable native ComboBox arrow/disabled rendering), `FluxSection` (collapsible groups),
  `FluxScrollView` (themed scrolling replacing white native scrollbars), `PrecisionControl`
  (label + slider + direct numeric entry + reset + modified-state indicator + tooltip),
  `Sparkline`, `MetricCard`.

### Global shell (`src/Portal.cs`, reconstructed)
- Application command header: FLUXFORM/PORTAL identity, version, explicit operational state
  badge, command palette access, settings access, gold/cyan structural accents. Native window
  chrome retained deliberately — custom titlebars break Windows snapping/DPI/accessibility.
- Workflow navigation rail: Studio / Avatars / Refinement / Capture / Profiles / Performance /
  Output / Settings with vector icons, active indicators, collapse-to-icon mode with tooltips,
  persisted collapse preference.
- Contextual inspector: resizable (drag seam, persisted width), collapsible, per-workspace
  title/description, unsaved-state badge.
- Studio command bar: Start camera (primary/gold), Synthetic demo (accent/cyan), Stop
  (danger), Clean output, plus live context chips for camera/identity/profile.
- Persistent status bar: status message, active profile, capture/transform/preview telemetry,
  output state.
- Legacy navigation aliases preserved: Appearance/Eyes/Skin/Lips → Refinement (with focus),
  Camera → Capture, Advanced/About → Settings. Validation entry points unchanged.

### Refinement — identity engine inspector (`src/RefinementWorkspace.cs`, new)
- All 84 registry-bound parameters remain accessible, reorganized into collapsible semantic
  sections: Master, Structure, Nose & Midface, Geometry Eyes, OCULATRIX groups, PHILTRIX,
  LIPTRIX, Mouth & Perioral, Skin & Complexion, Restoration.
- Every numeric parameter uses PrecisionControl: human label, current value, direct numeric
  entry, correct range/precision, individual reset, modified (gold) indication, tooltip,
  disabled states. Signed parameters render center-origin fills so positive/negative/neutral
  are visually distinct. Values, units, scale and serialization semantics are untouched.
- Live parameter search (debounced) across labels/identifiers/groups/subsystems — search never
  modifies values.
- Favorites: per-parameter star toggle; favorites reference the original bindings, persisted
  in portable preferences.
- Group reset scoped to the section; modified-count badges per section.
- Bounded appearance undo/redo (Ctrl+Z / Ctrl+Y, 96 operations) coalescing continuous slider
  drags into single operations (850 ms window). Pure GUI-layer history — no replay through the
  processing pipeline; each undo is one debounced revision like any edit.

### Secondary workspaces (`src/WorkspaceSurfaces.cs`, new)
- Studio inspector: session reality (identity/profile/capture), quick actions, effective
  configuration access, privacy disclosure.
- Avatars: identity gallery with bounded thumbnail cache (32 entries, file+timestamp keyed),
  active-identity gold indication, click-to-select wired through the existing hot-swap path
  (hard privacy barrier when live), consent guidance. Originals never modified.
- Capture: device/requested/negotiated mode cards clearly separating requested vs measured
  negotiated state; discovery/GPU information.
- Profiles: active configuration, persistence semantics (atomic JSON + sibling .bak), recovery
  draft state.
- Performance: FLUXSCOPE surface with measured-only metric cards (transform/capture/latency
  P95/GPU — unavailable values shown as unavailable, never fabricated), bounded sparklines
  (90 samples) updated on the existing ~1 Hz telemetry cadence, fully decoupled from frame
  processing.
- Output: clean-output state, output policy, receiver workflow guidance.
- Settings: portable runtime state, version, distribution/licensing summary, workspace
  preferences (nav collapse, layout restore), consolidated Advanced + About content.

### Interaction system
- Command palette (Ctrl+K): workspaces, camera/demo/stop/clean-output actions (availability-
  aware), profile save, diagnostics, plus every refinement parameter by label — selecting a
  parameter navigates and focuses the refinement search. Destructive actions are not included.
- Keyboard: Ctrl+Z/Ctrl+Y appearance history, Ctrl+K palette, existing Escape/Enter behavior
  preserved, FluxDropdown keyboard navigation.
- Mouse-wheel scrolling over the inspector no longer modifies parameters — precision sliders
  only respond to direct manipulation.

### Component-system overhaul
- White native scrollbars eliminated (FluxScrollView everywhere in the inspector).
- Native ComboBox replaced by FluxDropdown in all live paths (camera endpoint, capture preset,
  scheduler, affinity, compositor, output policy, enum parameters).
- Native TrackBar/NumericUpDown eliminated in live paths (GPEN blend, continuity hold, custom
  capture dimensions, all refinement parameters).
- Native CheckBox replaced by FluxToggle rows (output options, workspace settings, bool
  parameters).

## 3. Engine/privacy invariants — unchanged by design

- Command protocol, revision monotonicity, soft/barrier semantics, GPEN/avatar-generation
  fields, packet handling, strict frame acceptance (revision filtering, transfer sanity,
  <300 ms age), shared-memory transport, JPEG fallback: untouched files (`Engine.cs`,
  `ShmTransport.cs`, Python worker, registry).
- Clean output: dedicated STA thread, exact title `FLUXFORM Clean Output`, verified-frames-or-
  black only, no overlays of any kind added.
- Appearance edit path unchanged: same debounce clock, same soft/hard revision logic, same
  continuity-hold extension. GUI changes compose values; they do not alter dispatch semantics.
- No per-frame layout/animation/allocation added: telemetry renders at the existing ~1 Hz
  metrics cadence; sparklines append one sample per metrics packet; no UI work occurs in the
  frame intake path beyond what b2 already did.

## 4. Validation evidence

### Functional validation — `--heartlink-test` (synthetic replay, SHM transport)
Result: **passed**, 9/9 cases with the final PRISMATIX build:
`start via FLUXFORM.exe` · `preference backup recovery` · `startup black` ·
`SimSwap clean window` · `soft appearance edit zero-blackout` · `strict appearance blackout` ·
`face occlusion blackout` · `simulated disconnect and recovery` · `worker termination black`

Artifacts: `tests/generated/prismatix-heartlink-final.json` (final build),
`tests/generated/prismatix-heartlink.json` (intermediate build).

### Before/after performance — matched `--heartlink-test` comparison

Same harness, same replay inputs, same portable runtime, back-to-back runs on identical
hardware. Single-run evidence — directional, not statistically definitive:

| metric | baseline b2 | prismatix b3 | delta |
|---|---:|---:|---:|
| studio fps | 19.392 | 23.006 | +18.6% |
| clean output fps | 19.392 | 23.006 | +18.6% |
| paint cost | 6.986 ms | 4.087 ms | -41.5% |
| end-to-end latency | 123.647 ms | 94.068 ms | -23.9% |
| transfer cost | 0.332 ms | 0.192 ms | -42.1% |

Interpretation: throughput is replay-worker-capped in both runs, so FPS deltas reflect harness
variance more than GUI cost. The meaningful signals are paint cost, transfer cost and
end-to-end latency, all of which improved or held. **No regression was measured on any metric.**
The structural cost model supports this: no per-frame UI work was added, telemetry renders at
the pre-existing ~1 Hz cadence, and the paint path is unchanged. Extended interleaved trials
with `tests/benchmark_parity.py` remain the correct method for statistical confirmation and
are still recommended before general-availability release.

Artifacts: `tests/generated/baseline-heartlink.json`, `tests/generated/prismatix-heartlink-final.json`.

### Visual validation
`--visual-audit` harness (new, `--visual-audit <folder> <WxH>`) captures every workspace
programmatically. Evidence: `tests/generated/visual3/` (1600×900, 8 workspaces).
Screenshot-driven correction passes performed:
1. Fixed inspector width overflow (circular auto-size dependency) clipping numeric entry boxes.
2. Fixed FluxSection layout null-reference during construction.
3. Widened command buttons (truncated labels).
4. Replaced unthemeable native dropdowns/trackbars/numeric inputs/checkboxes.
5. Added debounce to refinement search (was rebuilding per keystroke).

## 5. Compatibility

- Profile format: untouched. Strict parser, schema v1 read / v2 write, atomic saves, .bak
  backups all preserved (heartlink case `preference backup recovery` passes).
- Portable preferences: additive keys only (`nav_collapsed`, `inspector_width`,
  `inspector_visible`, `favorite_params`); unknown-key tolerant reader; corrupted-file recovery
  path validated.
- UNLEASHED semantic import: untouched.
- Command-line validation harnesses: all entry points and arities unchanged; `--visual-audit`
  added.

## 6. Versioning

Reconnaissance had observed `0.3.0-b2` in the UI against `0.2.0.0`/`0.2.0-heartlink` assembly
metadata. In fact the in-progress source tree had already advanced: `Portal.cs` carried
`0.3.0-b3` and `Assembly.cs` `0.3.0.0` / `0.3.0-b3` before PRISMATIX modifications. Those
consistent values are verified in the final build — the version triad is reconciled and the
built executable identifies itself as FLUXFORM PORTAL 0.3.0-b3. No existing release was
overwritten; the portable tree in `dist/PORTABLE/FLUXFORM` was updated in place as the working
pre-release distribution, with the pristine b2 executable preserved at
`tests/generated/prismatix-baseline-dist/FLUXFORM.exe`.

## 7. Known limitations and deferred items

- **Live camera/OBS validation not performed in this environment.** All validation is synthetic
  replay over SHM. Physical-face occlusion behavior, receiving OBS capture, and sustained live
  comparisons remain interactive-desktop checks (pre-existing limitation, documented in b2).
- **Before/after throughput benchmarking**: heartlink harness FPS is workload-capped by the
  replay worker, not a GUI-overhead measure. A matched baseline-exe comparison using
  `tests/generated/prismatix-baseline-dist/FLUXFORM.exe` is the correct method and the harness
  is in place; a single-run matched comparison measured no regression on any metric and
  improvement in paint/transfer/end-to-end cost (see §4). Statistical confirmation via
  interleaved repeated trials (per `tests/benchmark_parity.py` methodology) was not completed
  within this session and remains recommended.
- DPI scaling: visual audit exercised 1600×900 at 100% scaling only. 125%/150% scaling,
  1280×720/1366×768/2560×1440 layouts, and reduced-width stress remain untested. The
  `--visual-audit` harness accepts arbitrary sizes to make this repeatable.
- Undo/redo covers per-parameter edits and group resets; whole-profile loads/imports reset the
  history boundary rather than being undoable as single operations.
- Avatar gallery scans `faces/`, `assets/`, and the current avatar's directory; there is no
  cross-device favorites/metadata store beyond the active selection (backward-compatible by
  design).
- Legacy per-tab draw methods (`DrawAppearance`/`DrawEyes`/`DrawSkin`/`DrawLips`) remain in
  `Aesthetrix.cs` as dead code for reference; they are unreachable from navigation. Removal is
  safe but was deferred to keep the diff reviewable.
- Command palette actions run availability-aware but do not yet expose camera discovery or
  output-policy switching.

## 8. Rollback

- Pre-change filesystem checkpoint: `recovery/` snapshots (see PRISMATIX-Reconciliation.md for
  the exact checkpoint created before modification; the workspace is not git-managed).
- Pristine b2 executable: `tests/generated/prismatix-baseline-dist/FLUXFORM.exe` (262,656
  bytes, pre-change build).
- Rollback procedure: copy the checkpoint `src/` over the working tree (or restore the whole
  snapshot), rebuild with `Build.ps1`, or drop the baseline exe into the portable tree. Engine
  scripts and Python worker were never modified, so no runtime rollback is required.
- User data (profiles, settings, diagnostics) is unaffected by the GUI overhaul in both
  directions; preferences written by prismatix are ignored safely by b2 except the additive
  keys, which older builds simply never read.

## 9. Asset/license changes

None. No new fonts, icons, images, or libraries. All iconography is owner-drawn vector work;
typography uses system fonts. THIRD-PARTY.txt constraints are unchanged and still govern the
portable bundle (private, non-commercial; upstream model rights restricted).

## 10. User-facing changelog (0.3.0-b3)

- Reconstructed application shell: command header with live operational state, collapsible
  icon navigation, resizable inspector, studio command bar, persistent status bar.
- Consolidated Appearance/Eyes/Skin/Lips into a single searchable Refinement inspector with
  precision sliders, direct numeric entry, per-parameter reset, modified-state indication,
  collapsible groups, favorites, and undo/redo (Ctrl+Z/Ctrl+Y).
- New Avatars gallery with thumbnails and one-click identity selection.
- New FLUXSCOPE telemetry surface with measured-only metric cards and history sparklines.
- Command palette (Ctrl+K) for navigation, actions, and parameter lookup.
- Fully themed components throughout: no more white dropdowns, blue sliders, or native
  scrollbars.
- Capture, Output, Profiles, and Settings reorganized with clear requested-vs-negotiated state.
- All transformation, privacy, clean-output, profile, and packaging behavior preserved.
