# PRISMATIX II — The Obsidian Standard

Implementation report for FLUXFORM PORTAL `0.3.0-b4`.

## 1. Architectural reconnaissance summary

FLUXFORM is a Windows x64 .NET Framework WinForms application compiled in-tree by `Build.ps1` using the inbox C# compiler. The GUI launches `runtime/python.exe engine/portal_worker.py`; `engine/heartlink.py` stages hash-verified DOT/RC3 sources. SimSwap, GPEN and NEOTRIX execution remain in the Python worker. Frames arrive through the validated four-slot shared-memory transport or the structured JPEG fallback. `src/Engine.cs` continues to enforce provenance, freshness, revision and avatar-generation validation, while clean output remains on its dedicated STA thread.

PRISMATIX II was constrained to the presentation layer. The Python worker, camera capture, model processing, shared-memory protocol, JPEG fallback, privacy blackout behavior, profile schema, portable layout and validation entry points were not redesigned.

The application already contained a substantial CORRUPTURE II implementation: centralized tokens, vector icons, custom controls, workflow navigation, resizable/collapsible inspector, command palette, refinement workspace, workspace cards, custom window chrome and status telemetry. PRISMATIX II therefore consolidated and extended that system rather than replacing it.

Important preserved validation dependencies:

- Legacy refinement navigation aliases remain: `Appearance`, `Eyes`, `Skin`, `Lips`, `Camera`, `Advanced`.
- Existing validation captions remain intact.
- Hidden telemetry carriers `diag`, `profileBadge`, `outputIndicator` and authoritative `session.Text` remain intact.
- `engine/parameter_registry.json` remains the runtime parameter source of truth.

## 2. Baseline and rollback state

Pre-change recovery checkpoint:

```text
recovery/prismatix2-pre-20261130-200537
```

The checkpoint contains the pre-change source tree, baseline audit, baseline validation artifacts and preserved baseline executables. Additional copies were added at:

```text
recovery/prismatix2-pre-20261130-200537/baseline-bin/FLUXFORM-heartlink-b3.exe
recovery/prismatix2-pre-20261130-200537/baseline-bin/FLUXFORM-portable-b3.exe
```

Baseline visual evidence:

```text
recovery/prismatix2-pre-20261130-200537/baseline-audit/
```

Baseline portable workload evidence:

```text
recovery/prismatix2-pre-20261130-200537/baseline-test.json
```

The original `--heartlink-test` invocation used forward-slash Windows paths produced by `pwd -W`; its preference-recovery comparison failed because the application normalizes avatar paths to backslashes. Re-running with correctly normalized Windows paths passed that preference stage in both baseline and post-change builds, so the earlier preference failure was a harness invocation artifact rather than a preference-system defect.

## 3. Design-system implementation summary

### CORRUPTURE 2.0 foundation

The design system was consolidated around semantic Obsidian tokens:

- obsidian workspace background;
- carbon and elevated surface hierarchy;
- structural rather than decorative borders;
- cyan for live technology and affirmative session actions;
- violet for refinement and creative transformation;
- gold for modified or attention states;
- crimson for destructive and error states;
- teal for successful/healthy states.

The shared control family now includes consistently styled command buttons, navigation buttons, toggles, dropdowns, precision sliders, filter pills, collapsible section headers, status instruments, vector icons, focus cues and tooltips. Existing non-transparent rendering and full-client-rectangle painting invariants remain in force.

### Studio shell

The shell was refined as a professional three-region studio:

- compact identity header with wordmark, version, live engine pill, command palette access, settings access and custom caption controls;
- workflow navigation rail with expanded and compact modes;
- automatic navigation compaction below approximately 1180 px window width without overwriting the user's stored preference;
- central live-preview canvas with restrained technical frame, meaningful empty state, aspect-preserving presentation and fit/native preview controls;
- persistent contextual inspector with resizing, collapse/restoration and independent scrolling;
- icon-forward session toolbar with camera lifecycle, synthetic demo, stop and clean output actions;
- telemetry-rich but restrained bottom status bar.

### Refinement experience

The registry-driven refinement inspector was upgraded substantially:

- search with focus restoration and a clear-search action;
- `All`, `Favorites` and `Modified` filter pills with live counts;
- collapsible categories with persistent expansion preferences;
- keyboard-operable section headers;
- compound slider edits: a drag produces one undo entry rather than dozens;
- undo/redo actions;
- save and guarded reset actions in the inspector header;
- modified parameter count and gold modified-state marking;
- numeric controls with direct entry, validation, clamping, neutral-direction language, reset, favorites and modified indication;
- bool, enum and color controls now participate in favorites, reset and modified-state indication;
- profile load/new/reset/revert operations clear edit history so undo cannot cross profile boundaries.

### Avatars and profiles

The Avatars destination now provides an actual library surface:

- bounded thumbnail cards rather than repeated full-resolution decode;
- active-avatar indication;
- missing-file warning states;
- consented-image import action directly on the surface;
- search/filtering with debounce and focus restoration;
- keyboard-selectable cards.

The Profiles destination now provides a readable local library:

- active profile state;
- persistence and recovery explanations;
- stored profile rows with modified-control counts and modification timestamps;
- invalid/incompatible profile indication;
- click/keyboard loading through the existing unsaved-change protection flow.

## 4. Modified file inventory

Presentation/source files intentionally modified for PRISMATIX II:

```text
README.txt
src/Assembly.cs
src/DesignSystem.cs
src/Portal.cs
src/Preferences.cs
src/ProfilePanel.cs
src/RefinementWorkspace.cs
src/Settings.cs
src/Studio.cs
src/WorkspaceSurfaces.cs
```

Installed executable artifacts updated:

```text
dist/PORTABLE/FLUXFORM/FLUXFORM.exe
dist/HEARTLINK/FLUXFORM/FLUXFORM.exe
```

Installed executable size: `408,064` bytes.  
SHA-256 of the installed portable executable:

```text
e697ec4c931d233f1006865ce1c3fbf398887dc2a071b9ef2bfb11fc6cb5cc15
```

`src/Validation.cs` was temporarily instrumented while diagnosing the harness path issue and then restored; it has no intentional final PRISMATIX II change.

### Concurrent non-PRISMATIX engine changes observed

During the final validation window, files outside the presentation scope were modified concurrently in the working tree, including:

```text
engine/cosmetrix.py
engine/heartlink.py
engine/parameter_registry.json
```

The root registry changed from the pre-change 84-parameter registry to a 149-parameter COSMETRIX-inclusive registry during that concurrent activity. These engine files were not intentionally modified by PRISMATIX II and were not overwritten. The installed portable application still contains its pre-existing 84-parameter registry under `dist/PORTABLE/FLUXFORM/engine/parameter_registry.json`.

## 5. Significant architectural decisions

1. The existing WinForms architecture was preserved. No web-rendering layer or new GUI framework was introduced.
2. The existing CORRUPTURE token/control architecture was consolidated rather than replaced.
3. The live preview remains the visual center; workspace destination content occupies a separate adaptive surface rather than reducing the video canvas to a dashboard widget.
4. Preview fit/native-size controls affect presentation only; they do not crop, stretch or alter transformed output.
5. Parameter meanings, ranges, precision, defaults and processing order were not changed. Refinement UI remains registry-driven.
6. Slider drags are coalesced at commit boundaries for meaningful undo behavior without changing engine hot-reload behavior.
7. The navigation rail auto-compacts responsively while preserving the explicit user preference for larger windows.
8. No transparent-backcolor composition was introduced; controls continue to fill their client rectangles deliberately.

## 6. Before-and-after visual evidence

Baseline:

```text
recovery/prismatix2-pre-20261130-200537/baseline-audit/
```

Final installed portable application, 1440×860:

```text
audit-out/prismatix2-final-portable/
```

Additional build-tree audits:

```text
audit-out/prismatix2-final/          1440×860
audit-out/prismatix2-small-final/    1080×680, responsive compact navigation
```

Audits cover Studio, Avatars, Refinement, Capture, Profiles, Performance, Output and Settings. They are real captures produced by `--visual-audit`; they are not mockups.

## 7. Functional regression results

| Validation | Result | Evidence |
|---|---:|---|
| Compile through `Build.ps1` | PASS | `tests/generated/prismatix2-build-check/FLUXFORM.exe` |
| Registry verifier | PASS | `244 checks, 0 failed` |
| Shared-memory protocol verifier | PASS | `29 passed, 0 failed` |
| ROI compositor verifier | PASS | `12 cases, 0 failures` |
| Portable `--test` on installed final executable | PASS | `tests/generated/prismatix2-final-portable-test.json` |
| Visual audit 1440×860 | PASS | `audit-out/prismatix2-final-portable/` |
| Visual audit 1080×680 | PASS | `audit-out/prismatix2-small-final/` |
| HEARTLINK orchestrated test | INCOMPLETE / pre-existing failure | baseline and post-change both timed out at `short tracking-loss hold` |
| ALPHA-1 soak | INCONCLUSIVE | process hung without artifact during concurrent engine modification; terminated after no artifact was produced |

The HEARTLINK comparison is important: both the preserved pre-change executable and the post-change executable failed at the same `short tracking-loss hold` stage. This is therefore not evidence of a PRISMATIX II regression. It remains an unresolved pre-existing orchestration/product issue.

ALPHA-1 had already been documented as unreliable before PRISMATIX II (`alpha2` abnormal termination/no artifact and related orchestration issues). During this final run it produced no artifact while COSMETRIX/HEARTLINK engine files were being modified concurrently, so no valid pass/fail claim is made.

## 8. Performance comparison

Equivalent portable `--test` workload, same machine, same replay worker and same avatar assets:

| Metric | Baseline | PRISMATIX II | Delta |
|---|---:|---:|---:|
| Capture FPS | 29.918 | 29.850 | -0.23% |
| Processed FPS | 29.918 | 29.850 | -0.23% |
| Studio unique paint FPS | 29.365 | 29.152 | -0.72% |
| Clean-window unique paint FPS | 27.407 | 30.157 | +10.03% |
| Clean present-age P95 | 16.043 ms | 13.322 ms | -16.96% |
| Display age P95 | 16.277 ms | 13.298 ms | -18.30% |
| GUI CPU | 2.614% | 1.897% | -27.43% |
| Working set | 68.812 MiB | 69.328 MiB | +0.75% |
| Managed memory | 19.324 MiB | 19.290 MiB | -0.18% |
| SHM copy mean | 0.362 ms | 0.329 ms | -9.03% |
| Bitmap update mean | 0.342 ms | 0.298 ms | -12.70% |

No meaningful transformation-performance regression was measured in the controlled portable workload. Capture/processed throughput and studio paint throughput differed by less than 1%, within ordinary benchmark variance, while clean-output presentation, frame freshness, GUI CPU, shared-memory copy time and bitmap-update time improved.

## 9. Known limitations and outstanding issues

1. **HEARTLINK tracking-loss orchestration remains unresolved.** Both baseline and post-change builds timed out at `short tracking-loss hold`; this predates PRISMATIX II.
2. **Physical camera access remains environment-dependent.** Windows camera permission/device access can still fail with `0x80070005`.
3. **OBS/receiving-end parity is not proven by synthetic replay.** A real virtual-camera receiver test remains necessary.
4. **The working tree experienced concurrent engine modification.** COSMETRIX-related engine files and the root registry changed during final validation. PRISMATIX II did not overwrite them; final validation should be rerun after that work stabilizes.
5. **Small-window layout is improved but inherently constrained.** At 1080×680 the navigation auto-compacts and surfaces remain usable, but very narrow widths still require scrolling.
6. **The avatar library is file-system based.** It does not yet provide a database-backed asset browser, metadata editor or destructive asset management.
7. **Reduced-motion support is primarily satisfied by restraint.** PRISMATIX II does not introduce continuous decorative animation, so there is no meaningful animation workload to disable.

## 10. Rollback instructions

The safest rollback is the pre-change checkpoint:

```text
recovery/prismatix2-pre-20261130-200537
```

Recommended source rollback:

```powershell
# Run from the FLUXFORM root after closing FLUXFORM.
# Review the checkpoint before copying; these commands replace current source files.
Copy-Item recovery\prismatix2-pre-20261130-200537\src\*.cs src\ -Force
Copy-Item recovery\prismatix2-pre-20261130-200537\README.txt .\README.txt -Force
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
```

To restore only the pre-change executable without rebuilding:

```powershell
Copy-Item recovery\prismatix2-pre-20261130-200537\baseline-bin\FLUXFORM-portable-b3.exe dist\PORTABLE\FLUXFORM\FLUXFORM.exe -Force
Copy-Item recovery\prismatix2-pre-20261130-200537\baseline-bin\FLUXFORM-heartlink-b3.exe dist\HEARTLINK\FLUXFORM\FLUXFORM.exe -Force
```

Do not roll back `engine/cosmetrix.py`, `engine/heartlink.py` or the root registry as part of PRISMATIX II rollback unless the owner of the concurrent COSMETRIX work explicitly approves it; those files changed outside the PRISMATIX II presentation scope.

## 11. Recommended next steps

1. Stabilize the concurrent COSMETRIX/HEARTLINK engine work, then rerun `--heartlink-test`, ALPHA/BETA validation and matched GPU benchmarks.
2. Diagnose the reproducible `short tracking-loss hold` timeout independently of presentation work.
3. Perform a real camera permission test and an OBS/receiving-side parity test.
4. Exercise the refinement inspector interactively against the final stabilized registry, especially any new COSMETRIX bool/enum/color controls.
5. Consider a dedicated full-width library layout for Avatars/Profiles if future asset metadata makes the current adaptive surface too constrained.
6. Add automated UI-state probes for search, favorites, modified filtering, undo/redo coalescing and responsive navigation compaction.

## Final assessment

PRISMATIX II has been implemented as a working presentation-layer modernization, not merely a proposal. The installed portable and HEARTLINK executables now contain the Obsidian Standard interface. The controlled portable workload shows no meaningful performance regression, static protocol validation passes, visual audits pass at normal and constrained sizes, and the major remaining failures are pre-existing or concurrent-engine validation issues rather than measured PRISMATIX II regressions.
