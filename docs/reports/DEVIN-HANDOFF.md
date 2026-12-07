# FLUXFORM PORTAL — HEARTLINK development handoff

This source snapshot includes the camera collection fix, GPEN blend input from 0 to 100 percent (two decimal places), and the clean-output update. The historical validation reports describe older stages. The notes below reflect the current snapshot.

## Build and local runtime

- Windows x64 WinForms GUI in src. Run PowerShell with the project folder as the working directory and execute powershell -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1. The portable output is dist\HEARTLINK\FLUXFORM.
- The worker uses existing DOT Python, local DOT source and the audited FLUXREFINE RC3 overlay. Local examples are documented in README.txt. The NVIDIA CUDA runtime, check­points, avatars and profiles remain local. Do not edit the production DOT tree or publish restricted material.
- Keep portable settings when replacing an existing build. Packaging must include a matching GUI and engine worker.
- tests\generate_replay.py creates test portraits. tests\replay_worker.py and tests\verify_heartlink.py exercise the replay bridge. See src\Validation.cs and HEARTLINK-Validation.md for the EXE invocation. The latest Windows replay exercised actual CUDA SimSwap, GPEN and OCULATRIX with procedural input.

## Current behavior and observed limits

- At 720p, one recent replay measured about 21.6 transformed frames/s and 20.7 accepted frames/s at the clean window. JPEG encoding averaged about 9.1 ms and the last observed decode took about 7.3 ms. Accepted frames do not measure OBS delivery. Live 1080p and parity with UNLEASHED remain unverified.
- Frame arrival schedules a coalesced UI refresh. The existing timer still handles expiry. The clean window bypasses scaling when dimensions match. Tracking loss holds the last transformed frame up to 750 ms from the last accepted frame. Disconnect, failure, and appearance revisions still clear output.
- Replay preserved output when navigating Appearance, Eyes, Camera, Profiles, Performance, Output, Advanced, and Studio. If a live tab still causes black output, identify the exact tab and compare Studio, the clean window, and the receiving OBS source.
- Camera enumeration found physical and virtual endpoints. Physical capture in the previous development session returned Windows error 0x80070005. The user's interactive MSMF probe advertised 1080p30 and 1080p60. Negotiated capture mode and rendered output dimensions are separate metrics.

## First Devin task

Read this file, inspect src and engine, and keep the current Windows build working. Investigate clean-output frame pacing against run_unleashed.bat. Record negotiated capture, actual transform throughput, pending-slot drops, encode/decode cost, and received or painted frames separately. Compare repeated runs with the same backend, resolution, avatar, GPEN and appearance settings. Reproduce face occlusion and any tab-specific blackout without allowing raw frames into the output. Keep the hold bounded and retain fail-closed handling for camera or worker death. Use a minimal patch supported by the measurements. If the environment cannot run Windows, webcam, CUDA or OBS, record the blocked checks and provide precise Windows reproduction steps. Do not claim parity from synthetic replay alone.
