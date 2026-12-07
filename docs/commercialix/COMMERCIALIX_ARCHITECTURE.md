# COMMERCIALIX Architecture Map

## Verified production execution path

1. `FLUXFORM.exe` — Windows x64 .NET Framework WinForms shell.
2. GUI starts `runtime/python.exe engine/portal_worker.py` in a worker process.
3. In `replace` mode the worker imports `engine/heartlink.py`.
4. `heartlink` verifies the pinned RC3 manifests, DOT source files and RC3 overlay files by SHA-256.
5. It copies the audited source to a temporary `fluxform-heartlink-*` directory, overlays RC3 files, applies exact-boundary production patches and imports `dot.__main__`.
6. CAMTRIX captures camera or generated replay frames. The RC3 SimSwap/GPEN/NEOTRIX pipeline transforms frames on CUDA.
7. `Bridge.offer` emits frames using shared memory when possible, otherwise structured JPEG packets.
8. `Engine.cs` validates provenance, freshness, revision and avatar generation before exposing frames.
9. Preview and `CleanOutputHost` consume verified frames; the clean window is isolated on a dedicated STA thread so Portal navigation does not own or block it.

This map is supported by source inspection and dynamic replay validation. Physical-camera behavior remains environment-sensitive and is not claimed as freshly validated here.

## Ownership boundaries

- **FLUXFORM / PORTAL**: product shell, user experience, process lifecycle, wire validation, profile/settings persistence, diagnostics and clean output.
- **CAMTRIX**: camera/replay acquisition boundary inside DOT.
- **NEOTRIX**: geometry, complexion, temporal stabilization and feature transformations inside the RC3 pipeline.
- **FLUXREFINE RC3**: audited overlay that materially modifies DOT behavior.
- **DOT**: upstream framework and model pipeline integration.
- **GPEN / RetinaFace / SimSwap / BiSeNet / ArcFace**: model/runtime subcomponents with separate provenance and licensing constraints.

These boundaries are not merely historical fragmentation. They currently provide useful isolation, especially process isolation and privacy gating. Consolidation is appropriate only at clearly duplicated boundaries, not by collapsing the worker into the UI process.

## Transport architecture

- Shared-memory transport: four-slot BGR24 ring, bounded, explicit sequence/revision/avatar provenance.
- Packet kind 6: shared-memory notification.
- Packet kind 7: structured JPEG fallback packet with provenance/timing header.
- Packet kind 1: legacy JPEG packet.
- Freshness ceiling for newly accepted frames: approximately 300 ms. Persistent policy is an explicit opt-in exception for retaining an already accepted frame.
- Output policies: Strict, Balanced, Continuity, Persistent, Live Camera. Continuity can retain the last verified frame for a bounded configured interval; Persistent is an explicit opt-in unbounded verified-frame hold; Live Camera is an explicit opt-in unmodified-camera passthrough during non-fatal tracking loss.

## Validation and integrity architecture

- DOT/RC3 source manifests are pinned by hash in both `heartlink.py` and `portable_runtime.py`.
- Model checkpoints are pinned by exact size/hash expectations.
- Portable repair is bounded to small audited files; large native/model artifacts require re-extraction.
- `parameter_registry.json` is the shared live-control source of truth.

## Recent architectural change

`engine/heartlink.py` now patches staged DOT so `faceswap_cv2` and `FOMM` imports are lazy. Production SimSwap no longer imports alternate engines merely because `dot.py` is imported. This was validated by `tests/verify_heartlink.py` returning 0 in a stripped candidate where the alternate-engine dependencies were absent. The original vendor files remain hash-verified before staging; the lazy-import transformation occurs only in the controlled temporary staging copy.

## Distribution architecture

`Build.ps1` compiles the WinForms application. `Build-Portable.ps1` invokes `packaging/build_portable.py`, which copies the GUI staging output, embedded runtime, DOT/RC3 sources, required checkpoints, manifests, repair payload and notices. Current build defaults are machine-specific and must be made reproducible before a release candidate can be independently rebuilt.

## Privacy invariants

- Never expose a raw-camera output packet except through the explicit camera-only Makeup mode or the explicit Live Camera output policy.
- Drop or black output on stale, invalid, wrong-generation or wrong-revision frames.
- Black output on worker errors, startup delays, shutdown, and tracking loss unless an explicit Continuity/Persistent hold has a verified frame available or Live Camera passthrough is explicitly enabled and the frame is fresh/protocol-authenticated.
- Keep clean output independent from UI navigation/modal dialogs.
- No telemetry, remote processing, mandatory accounts, subscriptions or paywalls.
