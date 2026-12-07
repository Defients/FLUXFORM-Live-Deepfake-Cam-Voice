FLUXREFINE v0.1.2 - Release Candidate (portable overlay)
===================================================
Close DOT. Extract into a NEW folder, e.g. <your-local-fluxrefine-checkout>
Run run_check.bat once. Then launch run_FLUXREFINE_FIDELITY.bat.
For more FPS use run_FLUXREFINE_PERFORMANCE.bat instead.
Each launch verifies the audited source hashes and update hashes, copies the DOT
source into a temporary session tree, and applies the tested Phase 5 overlay.
No production source replacement, no installer, no model or camera setting changes.
The saved profile is copied; complexion settings are neutralized in that copy.
Normal exit with Q cleans up the temporary source tree; reports are retained.
If source/config drift is detected, stop and re-audit; do not bypass the checks.
Original DOT / OMNITRIX launchers remain unchanged and do not load this overlay.

FIDELITY: GPEN 0.70, crease 0, midline 1, bicubic, guarded geometry,
neutral complexion, FLUXBLEND off, FLUXSHADOW soft.
PERFORMANCE: same but shadow off.
Measured private preview runs: 21.00 and 24.09 unique transformed FPS,
respectively; not controlled A/B runs. No FPS guarantee.

CLEAN PREVIEW
FLUXSCOPE HUD starts hidden. Focus the cam preview and press I to toggle it.
Telemetry remains active and reports are still written on normal exit.
Other debug panels are not changed.

PRIVACY AND DISCORD
Default launchers hold the last confirmed transformed preview for up to 1.5
seconds after its processing time, then show the original tracking-loss slate.
The preview is frozen during the hold; it does not track covered-face motion.
No frame is held before a successful transform, across a capture-session change,
or after a successful avatar switch. Reacquisition resumes normally.
PRIVATE RAW mode is unchanged; --loss-preview black selects the old policy.
This is not a comprehensive privacy guarantee: other preview modes, errors,
misdetections, hotkeys and external capture paths can expose raw imagery.
Before sharing, test privately (including face loss/reacquisition). Share
only the transformed DOT window, not the physical camera or desktop. Stop
sharing if any untransformed frame appears. Do not use raw/self-preview
or comparison modes when sharing. PRIVATE RAW launcher is private testing only.
Reports showed zero delivery frames: virtual camera/Discord output is NOT
validated; window sharing is the proposed demo path, not a verified integration.

Release is a consolidation of the tested Phase 5 overlay, not a final
production install. Pose/occlusion issues, advanced tracking continuity, interactive
controls and native OMNITRIX integration remain outstanding. Shadow processing
exceeds the preferred 2 ms overhead budget; performance option bypasses it.
No new face-processing algorithms added. Bounded preview hold is new. HUD visibility is now independent of telemetry. Windows execution of these wrapper launchers
is untested. To revert, close DOT and use your usual installed launcher.
