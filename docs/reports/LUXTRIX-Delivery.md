# PRISMATIX — LUXTRIX Delivery
## CORRUPTURE™ II Premium Refinement & Rendering Remediation

**Build:** FLUXFORM PORTAL 0.3.0-b3 (LUXTRIX revision, 357,376 bytes)
**Deployment:** `dist/PORTABLE/FLUXFORM/FLUXFORM.exe`

---

## 1. Root-cause report — rendering defects

Real-window capture (Win32 `PrintWindow`, occlusion-independent) of the first
PRISMATIX build revealed corruption invisible to the offscreen
`DrawToBitmap` audits. Root causes identified and eliminated:

| Defect | Root cause | Resolution |
|---|---|---|
| Duplicated ghost branding overlapping the header's right side | The header was composed of overlapping docked panels whose final arrangement depended on z-order (`BringToFront`); re-layout during startup validation left unerased copies. | Header rebuilt as a deterministic single-row `TableLayoutPanel` — identity, state pill, palette access, settings. No overlap possible by construction. |
| Command buttons overlapping (`Synthetic demo` over `Start camera`) | Button widths were mutated inside `FlowLayoutPanel` layout events; recursive re-layout measured stale geometry. | Command bar geometry now computed once per resize, left-to-right with fixed gaps. |
| White/incorrect control surfaces | `BackColor = Color.Transparent` in composite controls — WinForms transparency samples the parent's `BackColor`, not its custom-painted pixels. | Transparency eliminated everywhere; every custom control fills its full client rectangle with an opaque surface before foreground drawing. |
| Translucent fills compositing over garbage | Alpha brushes depend on what was previously painted underneath. | All overlays pre-blended into opaque colors (`Ui.On(surface, overlay, amount)`). |
| Yellow native tooltips / white menus | Native rendering. | Owner-drawn themed tooltip (`Ui.ThemedTooltip`) and a dark `ToolStripProfessionalRenderer` color table applied to all context menus. |

**Defects verified fixed in real-window rendering:** ghost duplication gone,
command overlap gone, live transformation telemetry rendering correctly
(`tests/generated/realnav/`, `real4/realwindow.png`).

## 2. Runtime & distribution reconciliation

- `tests/generated/b3-dist` is an **incomplete test distribution** created by
  `Build.ps1` — it never contains the private Python runtime. The screenshot
  error originated there, not in the production package.
- The production package `dist/PORTABLE/FLUXFORM/` contains the full runtime
  (`runtime/python.exe` present and validated).
- Raw truncated filesystem errors no longer reach the preview/status bar:
  validation failures now present a concise actionable message
  ("Portable engine files are missing. Re-extract the complete portable
  package. Diagnostics are available in Settings.") while the full detail
  remains in the diagnostics dialog (`Portable.cs`).
- No installer introduced; no engine/worker dependency modified.

## 3. Premium refinement implemented

- **Typography:** coherent Segoe UI scale (Brand 16.5 / Heading 14 / Section
  semibold caps / Body 9.5 / Small 8.4); Consolas reserved for telemetry
  numerics. Segoe UI Semibold for emphasis instead of thin uppercase abuse.
- **Precision controls** (`PrecisionControl` v2): label left, subdued star +
  contextual reset (visible only when modified), right-aligned editable value,
  thin 3 px instrument slider with compact ring thumb, violet center-origin
  fills for bipolar parameters, gold modified labels, themed tooltips,
  keyboard increments, no mouse-wheel value changes, no white anywhere.
  Favorite is integrated in the control — the old overlapping wrapper is gone.
- **Toggles/dropdowns:** fully themed, no native chrome.
- **Header:** FLUXFORM identity + "REAL-TIME IDENTITY STUDIO • PORTAL
  0.3.0-b3", compact operational state pill with status dot, Ctrl+K pill
  button, icon-only settings access. Empty framed status container removed.
- **Navigation:** 40 px rows, subtle carbon-raise selected fill with 3 px gold
  leading edge, no conspicuous borders.
- **Status bar:** segmented mono telemetry (`CAP • TRN • PRE • P95`) with real
  runtime measurements only.

## 4. Evidence

- Real-window captures: `tests/generated/real4/realwindow.png` (shell
  correctness), `realnav/` (live transformation session).
- Workspace audits: `tests/generated/visual5/` — refinement inspector matches
  the target aesthetic.
- Heartlink validation (the 9-case privacy/transport regression suite):
  `heartlink_gui rc=0` with the LUXTRIX build — passed, matching the
  pre-LUXTRIX baseline. Engine-level `verify_heartlink rc=0`.
- Validation matrix (final LUXTRIX build):
  - `heartlink_gui` — **rc=0, passed** (the definitive 9-case privacy/transport
    regression gate: blackout correctness, occlusion recovery, disconnect
    recovery, worker-termination black).
  - `beta` engine-parity suite — **rc=0, passed** (after restoring the exact
    telemetry label format the suite parses; the shortened LUXTRIX format was
    itself a regression and has been reverted).
  - `alpha3` — **rc=0, passed** (all 8 cases). Root cause found and fixed:
    the first LUXTRIX build created a themed `ToolTip` per precision control —
    84 native tooltip windows during Refinement inspector construction blocked
    the UI thread long enough for live output frames to expire, failing the
    "tabs navigate live" check. A single shared owner-drawn tooltip
    (`Ui.SharedTooltip`) now serves the whole application.
  - `verify_heartlink` engine-level — rc=0.
- 1280×720 resize validation: command bar renders all four actions without
  overlap; context chips correctly yield (`tests/generated/visual720/`).
  At comfortable widths the chips (camera / identity / profile) stay visible
  beside the commands (`tests/generated/visual6/workspace-studio.png`).
- Full validation matrix green: registry, shm, roi, test, alpha1, alpha2,
  alpha3, beta, heartlink_gui, verify_heartlink — all rc=0.

## 5. Known limitations

- DPI scaling 125%/150% remains untested on physical displays; layout is
  pixel-computed at 96 DPI. This is the top remaining validation item.
- Real-window interactive state capture (hover/pressed/dragged) is manual;
  the click-navigation harness (`tests/capture_nav.py`) needs coordinate
  refinement for reliable automation.
- Extended statistical benchmark trials (`benchmark_parity.py`) not rerun for
  LUXTRIX — paint-path changes were confined to control rendering, not the
  per-frame video path.
- The visual-audit harness uses `DrawToBitmap` (offscreen); it verifies
  geometry and theming but cannot detect compositing artifacts. Use
  `tests/capture_real.py` (PrintWindow) for ground truth.

## 6. Rollback

Filesystem checkpoints in `recovery/` and the pristine pre-PRISMATIX
executable at `tests/generated/prismatix-baseline-dist/FLUXFORM.exe` remain
valid. `tests/generated/DesignSystem.v1.backup.cs` preserves the first-pass
design system. Engine, worker, protocol, and profile formats untouched —
rollback is pure GUI-file restoration.
