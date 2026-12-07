# FLUXFORM PORTAL 0.2.0 HEARTLINK

CORRUPTURE™ Edition · Private Windows x64 integration · November 29, 2026 (America/New_York)

## What changed

The original PORTAL package ran standalone geometry. Start camera now launches the audited FLUXREFINE RC3 SimSwap pipeline under the existing DOT Python runtime. HEARTLINK stages verified sources in a disposable directory. It uses existing CAMTRIX, SimSwap, FLUXCORE detector-ahead and residency, GPEN-256 crop-native restoration, guarded FLUXPOSE, FLUXDETAIL resampling, NEOTRIX geometry and appearance, OCULATRIX, and FLUXSCOPE. The bridge intercepts verified output after inference and refinements and before OpenCV overlays. The standalone synthetic geometry demo remains available separately.

The GUI controls camera mode, selected avatar, appearance, eyes, and GPEN blend. Capture mode, avatar change and GPEN blend take effect on restart. Profile edits reach the running engine at a revision boundary, where the output blacks out while switching. PORTAL saves runtime paths, camera, capture preset, GPEN, last local profile and avatar path. Atomic writes retain a sibling backup. Existing DOT configs and personal profiles stay in place. The UNLEASHED preflight passed and its launcher SHA-256 remained unchanged.

## November 30 pacing instrumentation update

The worker and GUI now report separate capture, transform, pending-slot, encode, pipe, wire receive, decode, accepted-frame and unique-paint measurements. The clean-output test also uses an occluded procedural face rather than an empty frame for the tracking-loss case. Build.ps1 now works when Windows PowerShell 5.1 evaluates the default destination parameter.

In the matched 720p60 procedural replay run with the same backend, resolution, avatar, GPEN and appearance settings, eight stable one-second windows averaged 59.96 capture arrivals/s, 30.16 transformed/s, 30.16 worker sends/s, 30.05 wire accepts/s, 30.04 Studio accepts/s and 30.16 unique clean-window paints/s. Mean costs were 5.16 ms JPEG encode, 0.13 ms worker pipe write, 0.15 ms packet transit, 4.50 ms decode and 3.89 ms clean paint. Send, wire, display and clean-paint P95 intervals were all about 34.6–37.8 ms. Pending-slot drops, GUI overwrite drops, expired frames and encode-invalid frames were zero in those stable windows. These are synthetic replay results, not parity with UNLEASHED or OBS delivery.

A live EMEET SmartCam S600 MSMF probe negotiated 1280x720 at 60 FPS NV12 and measured about 60.1 distinct capture frames/s with zero backend slot overwrites. No face was present in that non-interactive run, so the fail-closed output correctly remained black and live transform throughput was not measured. Advertised modes included 720p60 and 1080p60 on the EMEET MSMF endpoint; the Brio endpoint advertised up to 720p30/1080p30 in this probe. Physical face occlusion, a receiving OBS capture and sustained matched live UNLEASHED/HEARTLINK runs remain interactive-desktop checks.

## Gate results

| Gate | Evidence and status |
| --- | --- |
| A · Engine connectivity | FLUXFORM.exe started the actual RC3 engine through the packaged worker. On the RTX 4060 Ti, SimSwap and GPEN-256 initialized on CUDA, the FP32 graph initialized, and residency parity passed. Runtime and stage telemetry reached WinForms. |
| B · Transformation | Actual face replacement executed on two procedural portraits using the normal engine loop with an injected camera replay. The separate output received changed frames. Live revisions reached the NEOTRIX and OCULATRIX settings; FLUXSCOPE observed the GPEN and OCULATRIX stages. Physical camera and 1080p sessions remain unverified. |
| C · Persistence | The GUI test wrote and reloaded runtime, camera, capture, GPEN and avatar preferences and recovered the previous file after deliberately corrupting the primary. Existing profile parser and save tests passed. Saved profile data is validated on load. |
| D · Privacy | The GUI test sampled black pixels in the clean output during startup, profile change, no face, simulated disconnect and worker termination. Verified output resumed after replay reconnection. Real hand occlusion, camera departure, physical disconnection and OBS capture still need an interactive test. |
| E · Performance | Matched replay ran the same inference route with the frame sink off and on. JPEG overhead was measurable and the encoder used a one-frame pending slot. The 95% throughput and 24 FPS objectives require a sustained physical-camera comparison. |
| F · Packaging | The build ran from a Windows directory containing a space and a Unicode character, with a different working directory. The private ZIP relies on the installed runtime, DOT and RC3. Standalone runtime and public redistribution remain separate. |

## Camera denial

Windows enumerated the endpoints. The original CAMTRIX capability probe used the camera from the installed UNLEASHED profile and received 0x80070005 on both Media Foundation and DirectShow in the same development context. The normal HEARTLINK worker also loaded the models and selected avatar, attempted the physical capture, reported the same code, and exited with zero transformed packets. This rules out a PORTAL-only selection failure for that comparison. The exact cause between the session's access restrictions, Windows privacy policy and competing camera ownership remains undetermined. No Windows privacy settings or registry settings were changed. Microsoft documents camera privacy as one source of this HRESULT. [Windows camera privacy documentation](https://learn.microsoft.com/en-us/windows/apps/develop/camera/camera-privacy-setting)

## Replay measurements

| Measurement | Observed |
| --- | --- |
| Prior UNLEASHED audit | 23.92 unique transformed FPS with the historical raw-preview configuration. Roughly 102 ms P95 frame age. Different input, settings and output policy. |
| HEARTLINK sink disabled | About 20.2 engine frames/s over four late, active replay windows. |
| HEARTLINK worker sink enabled | About 20.9 engine frames/s over four late, active replay windows in the matched worker test. About 8.4 ms mean JPEG encode. |
| FLUXFORM.exe with clean output open | Sample windows across two runs varied from about 12 to 20 accepted frames/s. Mean JPEG encode was about 9–11 ms and the worker measured about 0.3–0.4 ms per encode-to-pipe-write step. |
| FLUXFORM.exe age and draw | The final run observed about 215 ms P95 worker frame age, 208 ms last accepted Studio frame age, 10.6 ms last JPEG decode and 6.6 ms for a timed offscreen Studio paint. No pending encoder slot overwrites in that window. Actual displayed OBS FPS remains unmeasured. |

These are short procedural replay observations, with uncertain run-to-run variance. JPEG runs outside inference on a dedicated encoder and the GUI consumes its newest valid frame. This evidence does not isolate JPEG as the source of the slower GUI run or justify replacing the transport yet.

## Continue on the interactive desktop

1. Extract the private ZIP. In Advanced choose the existing DOT Python, DOT src\dot folder and FLUXREFINE phase1\rc3 folder. Run **Check CUDA and model startup**.
2. With the prior camera session closed, select a consented avatar in Avatars. Discover the camera, inspect modes, then select it. Use Performance for the 720p60 reference. Click **Start camera**.
3. Verify actual face replacement and adjust one Appearance and one Eyes control. Save the profile, stop and relaunch. Confirm the selections and the saved appearance.
4. Capture **FLUXFORM Clean Output** as a separate OBS window source. With the receiver private, verify startup, hand over face, leaving the frame, disconnect, recovery, stop-before-avatar-change, shutdown and restart. Use the original CAMTRIX probe in the same desktop session if camera access is still denied.
5. Run an equivalent sustained UNLEASHED and HEARTLINK comparison with the same camera, avatar, controls and GPEN blend. Measure repeated active windows and the actual receiving OBS output. If JPEG or UI costs are consistently material, evaluate a bounded shared-memory transport.

Build with Build.ps1. Source tests generate the local replay artwork with tests\generate_replay.py, then exercise the real worker with tests\verify_heartlink.py and tests\replay_worker.py. The EXE's internal replay test accepts --heartlink-test followed by Python, DOT package, RC3 folder, replay_worker.py, generated avatar, generated target and result file. Extract under a fresh folder and keep the v0.1 package separately for rollback. No prior DOT restoration is needed. Licensing and credits are in THIRD-PARTY.txt and the existing FLUXFORM release audit.
