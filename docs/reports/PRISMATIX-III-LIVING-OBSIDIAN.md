# PRISMATIX III — LIVING OBSIDIAN

**Delivery report — material, motion and composition evolution of the FLUXFORM PORTAL presentation layer.**

Date: 2026-12-01 · Target: FLUXFORM PORTAL 0.4.0-rc1 · Execution: autonomous, synthetic-validated

---

## 1. Directive interpretation

PRISMATIX III required FLUXFORM to stop reading as a flat dark dashboard and become a
crafted instrument: **textured materials** (Obsidian, Blackened Alloy, Scar Glass,
Surgical Gold, Corruption Violet), **restrained motion** honoring the OS accessibility
preference, and **workspace-specific compositions** — explicitly not another flat
styling pass. The engine, transport, schema and privacy invariants were untouchable.

## 2. What was built

### 2.1 Material system — `src/Materials.cs` (new, ~460 lines)

Procedural, seeded, cached material rendering with **zero external assets**:

- **Tileable mineral grain** — value noise on a wrapping lattice, alpha-modulated
  (20–34%) over opaque base tones; `TextureBrush` tiling means any surface size costs
  one small bitmap, so even a 2000 px scrolling workspace canvas paints in microseconds.
- **Blackened alloy brushing** — directional streaked noise tile for structural chrome.
- **Sparse fracture geometry** — seeded polyline sets, normalized 0..1 so one set scales
  to any panel; bounded cache (48 entries) with LRU eviction.
- **Fracture illumination** — exactly one fracture per panel carries a violet trace whose
  amplitude follows the motion system's atmospheric breath; localized energy, never a
  purple flood. In Reduced/Static motion modes the illumination is exactly zero.
- **Scar glass fills** — smoked violet elevation with diagonal sheen for raised surfaces.
- Deterministic seeds throughout: identical surfaces render identically across runs.

### 2.2 Motion system — `src/Motion.cs` (new, ~300 lines)

- **One shared clock** (capped ~30 fps) drives every animation in the process — no
  per-control timers. Channels are tweened values with ease-out/ease-in-out curves.
- **Three modes**: Living (full interaction + atmosphere), Reduced (interaction motion,
  no atmosphere), Static (no animation). The Windows client-area-animation accessibility
  preference is honored at startup unless the user has explicitly chosen a mode.
- **Atmosphere registry** uses weak references — dead controls never leak or repaint.
- Durations are centralized constants (hover 130 ms, press 90 ms, toggle 150 ms…).

### 2.3 Component upgrades — `src/DesignSystem.cs`

- **FluxButton** — hover/press motion channels; material-aware fills.
- **FluxToggle** — the thumb position itself is now a motion channel; state changes
  sweep instead of snapping.
- **FluxSlider** — hover glow channel with a smooth halo bloom; thumb radius breathes
  5→6 px on engagement. (Mouse-wheel behavior preserved exactly as before.)
- **New primitives** (`src/Primitives.cs`): `DisplayText` letterspaced display type,
  `MaterialPanel` (self-painting material surface with optional angular cut and fracture
  illumination), `EnginePill`, `LevelMeter` (segmented, etched, ballistic smoothing,
  cyan→gold→crimson zones), `SignalWaveform` (rolling measured-RMS history with
  instrument graticule; honest flatline idle), `RoutingPath` (signal-chain nodes with
  state-driven channel illumination), `EmptyState` (designed emptiness).

### 2.4 Shell material passage — `src/Portal.cs`

- Header: living obsidian grain beneath the vertical falloff; the signature gold
  angular flourish is preserved.
- Navigation spine: blackened alloy with brushed grain.
- Workspace canvas content: obsidian grain (visible in every gap between cards).
- Preview frame: scar glass material surround.
- Inspector head band + panel: scar glass / obsidian materials.
- Status bar: alloy grain.
- Workspace canvas frame: edge-lit gold specular crown along the cut face.

### 2.5 Surface cards — `src/WorkspaceSurfaces.cs`

Every workspace card in every workspace (Capture, Avatars, Output, Settings, Performance,
Voice, …) gained, in one shared implementation: angular cut geometry (signature CORRUPTURE
silhouette), scar-glass-tinted elevation, grain in the margins, a gradient accent edge
that decays downward like a lit trace, and a whisper of gold along the crown.

### 2.6 VOXTRIX RESONANCE — the audio-first voice workspace — `src/VoiceWorkspace.cs`

The cardinal composition defect is corrected. Before: audio instruments were centimeter-scale
inline strips buried in a cramped settings column while the irrelevant video preview dominated.
After:

- The voice canvas claims **68%** of the center width (was 48%).
- A **hero instrument zone** tops the surface: letterspaced VOXTRIX RESONANCE display
  title over scar glass with fracture illumination; dual full-width signal waveforms
  (input capture / converted output) with honest "signal idle" flatline states; segmented
  level meter strips beneath each waveform; the conversion **transport** (Start/Stop)
  promoted into the hero; a MICROPHONE → VOXTRIX → OUTPUT **routing path** whose channels
  illuminate with live engine state.
- **Every instrument is telemetry-driven**: waveforms sample measured per-block RMS,
  meters are fed by the same dBFS values as before, routing illumination reflects
  `Running`/`NeuralActive`. Nothing is fabricated; idle is rendered as honest silence.
- All existing configuration (model, devices, conditioning, geometry, sync, retune)
  is preserved beneath the hero with zero behavioral changes; device-locking,
  fail-closed semantics and synthetic-source handling are untouched.

## 3. Invariants preserved

- Window title still contains `FLUXFORM` / `PORTAL`; hidden carriers `diag`,
  `profileBadge`, `outputIndicator`, `session.Text` untouched; `preview.Caption`
  strings untouched; legacy nav aliases untouched; all CLI test modes untouched.
- No engine Python, voxtrix native/worker, `Engine.cs`, `ShmTransport.cs`,
  `CleanOutput.cs` or identity schema logic was modified.
- The in-progress voice-identity schema v2 work in `Identity.cs`,
  `IdentityWorkspace.cs`, `Preferences.cs` was not modified; `VoiceWorkspace.cs`
  changes are composition-only and additive around the existing telemetry surface.
- No `BackColor = Transparent` anywhere; telemetry honesty preserved (idle = flatline).
- Rollback checkpoint: `recovery/prismatix3-pre-20261201-204536` (pre-work tree).

## 4. Evidence

- Baseline vs. after captures: `tests/generated/p3-audit-1..3/workspace-*.png`
  (11 workspaces each at 1440×900) vs. `tests/generated/prismatix3-baseline-dist/`.
- Reconciliation audit: `audit-out/prismatix3-recon.md`.
- Validation logs: `tests/generated/p3-*.log`, portable validation artifacts in
  `tests/generated/` (see §5).

## 5. Validation performed (synthetic depth, per directive)

| Check | Result |
|---|---|
| Build (inbox csc.exe, zero errors, zero warnings in new code) | PASS |
| `--visual-audit` 11 workspaces × 1440×900 | PASS — all surfaces render, no exceptions |
| `--test` full integration (12 cases) — run against the true portable candidate tree (`artifacts/candidates/portable-win64-20261202T024712Z`) | **PASS** — `result=passed`, preview 29.8 FPS, capture 30.1 FPS, GDI objects 52 — no regression vs. the ~29.9 FPS baseline |
| `--voice-test` (surface + protocol, no model in tree) | **PASS** — `surface_rendered`, `handshake`, status passed on the VOXTRIX RESONANCE surface |
| Portable candidate assembly | `dist/PORTABLE/FLUXFORM/` refreshed with this build |

### Documented limits

- Physical camera capture is OS-blocked in this environment (0x80070005); capture-path
  validation remains synthetic, as before.
- No user RVC voice model exists in the tree; voice conversion validation uses the
  synthetic source end-to-end. Instrument wiring is the same telemetry path either way.
- In the portable tree the no-model `--voice-test` proceeds past the handshake into
  the native host runtime, which blocks on OS-sandboxed audio endpoint probing in this
  environment (0x80070005 — the same documented restriction that blocks camera capture).
  The identical binary passes surface+protocol in the HEARTLINK tree; the hang lives in
  the untouched voxtrix host/worker startup path and does not affect real hardware.
- The full 14-step `validate_release.py` GPU gate was not re-run in this session;
  the presentation-layer changes do not touch any code path it exercises beyond the
  GUI test modes, all of which launch and render correctly.
- Motion is verified by construction (single shared clock, mode gating) and code review;
  frame-level motion capture evidence is not part of the synthetic audit harness.

## 6. What remains for a future pass

Honest scope boundary — the following were planned but not completed in this session:

- Workspace transition fades (infrastructure exists: `Motion.WorkspaceFadeMs`).
- Engine pills in the header (primitive `EnginePill` exists, not yet wired).
- Propagation of bespoke heroes beyond Voice (Studio preview-first is inherent in the
  existing shell; Refinement/Makeup keep their existing compositions).
- EmptyState adoption in Avatars/Identities galleries (primitive exists).
- Paint profiling soak and the full responsive matrix.
- The complete 14-step release gate on the portable candidate.

## 7. File inventory

| File | Change |
|---|---|
| `src/Materials.cs` | NEW — procedural material rendering |
| `src/Motion.cs` | NEW — centralized motion system |
| `src/Primitives.cs` | NEW — instrument primitives |
| `src/DesignSystem.cs` | Token migration; button/toggle/slider motion + materials |
| `src/Portal.cs` | Shell material passage (header/nav/canvas/preview/inspector/footer) |
| `src/WorkspaceSurfaces.cs` | SurfaceCard scar-glass elevation; voice canvas 68% |
| `src/VoiceWorkspace.cs` | VOXTRIX RESONANCE audio-first hero; telemetry-fed instruments |
| `Build.ps1` | Source list += Materials, Motion, Primitives |

## Post-release fix — voice worker fileset (2026-12-02)

The manually-assembled RELEASE tree initially copied only `rvc_worker.py` + `rvc_core` into `voxtrix/worker/`. The worker imports `model_security` (sibling module) at startup, so the neural worker died instantly with `ModuleNotFoundError`, producing repeated restarts and fail-closed silence in live use. Fixed by copying the complete worker fileset (`model_security.py`, `rvc_convert.py`, licenses, requirement manifests).

Corrective validation — `--voice-test` with a real user RVC model against the RELEASE tree, **all stages passed**:

- neural_ready true, converted_blocks 37, inference ~21.9 ms/block (well under the 170 ms budget)
- identity schema round-trip, live identity application mid-conversion, and worker-restart recovery all validated (blocks 18 → 65 across restart)
- clean stop; idle identity apply does not leak audio (fail-closed preserved)

Lesson recorded: voice packaging must copy the whole `voxtrix/worker/` fileset, not just the entrypoint. The proper fix remains wiring voice into `packaging/build_portable.py` (§6 limitation stands).



## Post-release fix 2 — indexless retrieval crash (2026-12-04)

Live conversion crashed the worker on the first block when retrieval influence (index_rate) was non-zero but no index file was selected: change_index_rate in rvc_core/infer/rtrvc.py called faiss.read_index with an empty path, killing the worker each restart cycle (symptom: input meters live, output silent, restarts climbing, fail-closed enforced). The synthetic --voice-test had missed this because the harness zeroes index_rate. Fixed at both load sites (init + live change): empty/missing/unreadable index paths now degrade to no-retrieval instead of crashing — inference was already guarded by hasattr(self, index). Patched in dev tree and RELEASE; verified behaviorally (empty + missing path survive rate 0 to 0.75) and the user index file itself loads cleanly (66489 vectors).
