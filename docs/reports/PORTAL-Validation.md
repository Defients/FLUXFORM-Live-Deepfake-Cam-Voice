# FLUXFORM PORTAL 0.1.0-dev

CORRUPTURE™ Edition · Private Windows x64 development build · November 29, 2026 (America/New_York)

## Build and scope

The extracted folder runs FLUXFORM.exe through the Windows .NET Framework. Windows 11 includes a supported framework version. PORTAL uses a WinForms shell and a separate Python process to preserve the installed inference environment. It takes paths either from the portable folder layout or from an explicit selection in Advanced. The GUI and the worker require neither a registry entry nor elevation. The supplied package contains the shell, adapter, neutral profile, instructions and notices. Local Python, CAMTRIX, NEOTRIX and the selected detector remain prerequisites.

PORTAL imports CAMTRIX directly for camera enumeration, native capture and negotiation, avoiding the DOT package initializer. It verifies the existing NEOTRIX geometry against the audited hash before loading it. The first development path uses the installed MediaPipe Face Mesh CPU detector or a separately selected checksum-verified Face Landmarker task with a compatible Tasks runtime. The executable uses system fonts, standard Windows controls and static CORRUPTURE chrome. The capture window has a separate drawing surface.

## Reconciliation

| Area | Result |
| --- | --- |
| FLUXFORM staging | The existing neutral configurations, preflight, dependency and model manifest, notices, and release gates informed the build. The new project does not overwrite the staging folder. |
| Installed DOT and UNLEASHED | The current launcher pins a FLUXREFINE RC3 runner and selects personal camera, NEOTRIX and OCULATRIX profiles plus GPEN. PORTAL reads the installed CAMTRIX and NEOTRIX modules and leaves the launcher, runtime, configs and backups in place. |
| FLUXREFINE, NEOTRIX and CAMTRIX | The RC3 report and rollback history are retained in their projects. The installed and original NEOTRIX geometry bytes matched the reviewed hash. PORTAL uses that standalone geometry function and the existing CAMTRIX lifecycle rather than creating new cosmetic or capture algorithms. |
| Controls and profiles | Geometry and eye-geometry controls, neutral defaults, profile CRUD/import/export, atomic saves, duplicate/type/range/version checks, unsaved state and opt-in draft recovery are implemented. GUI smoke covers the profile parser and save round trip. Dialog operations and draft recovery still need manual verification. Camera, runtime and output choices are session-only. Migration awaits a second schema. |
| Capture and output | CAMTRIX endpoint discovery worked. Advertised mode query and real capture remain blocked in this session. The pop-out, mirror and native-size Studio controls are implemented. OBS receiver behavior, real disconnection, reconnect and real tracking-loss behavior require external validation. |
| Engine scope | SimSwap avatars, GPEN, FLUXCORE, RC3 GPU or restoration tuning, OCULATRIX, skin, lips, background and other cosmetic modules remain outside this geometry build. The audited CPU Tasks path was previously smoke-tested separately. Positive landmark detection and end-to-end camera transformation remain open. |
| Portability | The executable launches without an installer. The tested build still requires a local Python environment and compatible engine source. A self-contained inference runtime, clean-machine test, different-volume test, and high-DPI comparison are open. |
| Release readiness | Hold tester handoff and publication. The exact runtime, detector artifacts and outbound licensing need review; an allowlisted private development build is available locally. |

## Validation evidence

- Built with the Windows x64 .NET Framework compiler. Ran the resulting GUI from a relocated directory containing a space and a Unicode character with Windows as the working directory.
- The integrated GUI test passed strict profile parsing and atomic save/replace. It exercised generated input, live edits, clean-output resize, synthetic tracking loss and recovery, black output for neutral appearance, stop and relaunch. It sampled rendered clean-output pixels in standby, tracking loss and neutral states.
- The worker rejected empty settings, missing or out-of-frame landmarks, a constant image with no changed pixels, and a wrong Face Landmarker artifact. The rejection occurred before camera access for the wrong artifact.
- Windows returned nine endpoint records across Media Foundation and DirectShow, and NVIDIA discovery returned an adapter. Opening all four physical endpoint records for capability inspection failed with HRESULT 0x80070005. The camera test did not obtain a valid session or camera-derived images. Camera-open success, positive detector results, and backend reconnect cannot be inferred from discovery.
- The private test environment reported Python 3.8.20, NumPy 1.22.0, both OpenCV wheel distributions at 4.5.5.62, MediaPipe 0.10.5 and PyYAML 5.4.1. The legacy environment was used as-is. This is not a clean-machine dependency recommendation.

## Benchmark

| Path and measurement | Result |
| --- | --- |
| Historical RC3, saved profile, private raw-preview reference from the prior audit | 23.92 unique transformed FPS for about 123 seconds. The directive also records 41.60 ms mean, about 102 ms P95 frame age and 6.5 GiB reported VRAM. |
| Historical RC3, later hold/black runs from the prior audit | About 9.67–11.39 unique transformed FPS over roughly 14 seconds per run. Receiving-side FPS unmeasured. |
| PORTAL 720p generated frame and landmark fixture, 180 iterations | About 159 geometry-and-gate iterations/s at 6.30 ms mean. About 66 iterations/s including JPEG encode at 15.09 ms mean. |
| PORTAL 720p30 GUI synthetic smoke | About 30.0 worker packets/s, 29.0 Studio accepted packets/s, and 26.9 clean-window accepted packets/s. Pop-out worker frame age was 17.2 ms P95 and 20.3 ms P99. |

The generated fixture repeats an image and does not load a detector. These measurements establish neither unique camera FPS nor OBS delivery FPS. They cannot validate the 95% equivalent-engine target. For a matched benchmark, use the same consented input, settings and camera mode over repeated runs. Compare a headless implementation and the GUI with preview, diagnostics, control changes, pop-out and actual receiver active. Collect acquisition/unique/delivery FPS, two frame-age percentiles, process CPU and memory, GPU use and VRAM, drops and duplicates, errors, tracking loss and responsiveness. Include a sustained run.

## Privacy and operation

A frame is eligible for video only after NEOTRIX applies a non-neutral transform with validated landmarks and changes pixels inside the effect region. No original-frame packet exists. Output clears on session changes, errors, or invalid and stale frames. The worker and GUI check frame freshness. The geometry effect can preserve identity and unmodified areas of the face, body and scene. It should never be used as anonymization. Loss detection with a physical camera should be verified at the receiving surface before sharing.

For local reproduction, extract the ZIP, select the existing Python and DOT package folder in Advanced, and run Synthetic demo first. Use Camera to choose the endpoint and inspect supported modes. Adjust geometry before starting capture. Select the clean output window in OBS Window Capture to test downstream delivery. Bring up the receiving scene privately and verify startup, neutral, occlusion, disconnect, reconnect, profile change, shutdown, and error behavior. Repeat on a clean Windows 11 test setup with the reviewed runtime and a consented input. Use two capture modes plus a path with spaces and Unicode, a second volume if available, and 100% and higher scaling. Confirm clean relaunch and optional OBS Virtual Camera behavior separately.

## Build and rollback

Run Build.ps1 in the source folder to build dist\FLUXFORM. Use its Destination option for a separate test folder. Run the executable with --test followed by the absolute Python path, DOT package folder, and result file path for the GUI smoke test. Run tests\verify_camera.py with the DOT package folder as its only argument to repeat neutral hardware validation. The script prints aggregate evidence and stores no frames. The Python worker self-test accepts self-test --source followed by the DOT package folder.

Close PORTAL before removing or replacing its extracted folder. Export wanted profiles and keep a copy of the portable profiles folder if moving builds. No DOT restore is required for this build. Production rollback assets remain in the original DOT and FLUXREFINE locations. Review THIRD-PARTY.txt together with the original FLUXFORM provenance and runtime audit for licensing and distribution decisions.
