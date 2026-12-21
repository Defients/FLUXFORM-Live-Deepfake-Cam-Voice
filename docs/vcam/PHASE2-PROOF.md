# FLUXFORM virtual camera — Phase 2 proof-of-concept

Status: **local proof implementation built; elevated registration and receiver hardware validation still required**  
Date: 2026-12-10

## Implemented pieces

- `vcam/native/FluxformVcamSource` — native Windows 11 Media Foundation virtual-camera media source derived from the MIT `smourier/VCamSample` reference and modified for FLUXFORM.
- `vcam/native/FluxformVcamCtl` — native proof/controller executable. `--run` owns a session camera and writes a deterministic validation pattern; `--host` owns only the camera session while FLUXFORM owns pixels.
- `vcam/native/shared/FluxTransportWriter.*` — native writer used by the standalone proof controller.
- `src/VirtualCamera.cs` — managed proof sink bridge consuming `IProgramOutputSink` events, writing canonical BGR frames, explicit black state, and a heartbeat to the shared transport.
- `vcam/Build-Vcam.ps1` — builds both native projects.
- `vcam/Install-Vcam.ps1` / `vcam/Uninstall-Vcam.ps1` — elevated proof registration helpers.
- `tests/verify_vcam.py` — static invariant checks for the tightened 300 ms watchdog, HKLM registration, unique CLSID, attribution, CPU-buffer proof posture, and no silent inclusion in the portable base build.

## Transport contract v1

The transport is a file-backed memory mapping at
`%ProgramData%\FLUXFORM\vcam\transport.bin` unless `FLUXFORM_VCAM_TRANSPORT` is
set for isolated native/writer tests.

Fixed little-endian layout:

| Offset | Type | Meaning |
|---:|---|---|
| 0 | u64 | write sequence, odd while a frame write is in progress |
| 8 | u32 | magic `FFVC` (`0x43564646`) |
| 12 | u32 | version `1` |
| 16 | u32 | state: 0 empty, 1 live, 2 explicit black |
| 20 | u32 | width |
| 24 | u32 | height |
| 28 | u32 | packed BGR24 stride |
| 32 | u32 | frame-rate numerator |
| 36 | u32 | frame-rate denominator |
| 40 | u64 | canonical frame sequence |
| 48 | u64 | capture QPC |
| 56 | u64 | producer heartbeat QPC |
| 64 | u64 | heartbeat frequency |
| 72 | u32 | producer PID |
| 76 | u32 | flags: 1 held, 2 passthrough, 4 manual camera |
| 80 | u64 | payload byte count |
| 96 | u64 | end write sequence |
| 128 | bytes | packed BGR24 payload |

The heartbeat is updated independently of frame cadence. This is required
because legitimate holds intentionally repeat old program pixels. The media
source emits black unless the heartbeat is no more than 300 ms old and the
transport state is live. Torn sequence reads are treated as black.

## Build

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\vcam\Build-Vcam.ps1
```

Expected outputs:

- `vcam\native\FluxformVcamSource\x64\Release\FluxformVcamSource.dll`
- `vcam\native\FluxformVcamCtl\x64\Release\FluxformVcamCtl.exe`

## Elevated proof install

Run once elevated:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\vcam\Install-Vcam.ps1
```

The script copies the proof binaries to `%ProgramData%\FLUXFORM\vcam\native`,
grants `NT AUTHORITY\LocalService` read/execute access needed by Camera Frame
Server, grants inherited read access to the transport directory, and registers
`FluxformVcamSource.dll` in HKLM through `regsvr32`.

The base portable tree does not install or require this add-on. Runtime use is
unelevated.

Uninstall registration elevated with:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\vcam\Uninstall-Vcam.ps1
```

The uninstall script intentionally leaves diagnostic files in ProgramData.

## Standalone hardware validation pattern

After registration:

```powershell
& "$env:ProgramData\FLUXFORM\vcam\native\FluxformVcamCtl.exe" --run --width 1280 --height 720 --fps 30
```

Then open `FLUXFORM Camera` in Windows Camera, OBS, or another receiver. The
proof pattern should move. Press Ctrl+C for graceful removal. For the death
test, kill the controller process while the receiver is open; the receiver must
black out or lose the device — it must never retain a frozen final face/frame.

## Managed FLUXFORM writer proof

Set these environment variables before launching the portable executable:

```powershell
$env:FLUXFORM_VCAM='1'
$env:FLUXFORM_VCAM_CTL="$env:ProgramData\FLUXFORM\vcam\native\FluxformVcamCtl.exe"
```

Then start FLUXFORM and run a normal transformation session. The hidden
proof integration creates the canonical output host even when the clean-output
window is never opened. `src/VirtualCamera.cs` consumes canonical events and
writes the transport on background writer/heartbeat threads. A present frame
starts the controller in `--host` mode, which owns the session-lifetime camera.

This integration is deliberately hidden behind environment variables. It is a
proof hook, not the final Settings/Output user interface or packaging model.

## Local validation already run

- Native Release x64 build of `FluxformVcamSource.dll`: passed.
- Native Release x64 build of `FluxformVcamCtl.exe`: passed.
- Managed FLUXFORM build: passed.
- `--authoring-test`: passed, 68 cases, including transport wire-header,
  payload, sequence-consistency, explicit-black, canonical sink regression,
  canonical identity-veil (window-independent gate, pre-swap drop, unbounded
  hold, barrier-release), split-composition column exactness, veil byte-equality
  and crossfade completion cases.
- `--identity-transition-test`: passed, 6 cases, 0 anomalies — windowed blur
  hold, crossfade, rejection retention and recovery semantics unchanged after
  the canonical-composition rework.
- `tests/verify_vcam.py`: passed, including composition-parity invariants
  (shared canonical composer, no forked implementations, no reintroduction of
  conservative black-on-reference).
- Attempting to start the unregistered camera produced the expected COM
  `0x80040154` failure; no partial registration was performed.
- After owner-approved elevated registration, ffmpeg/DirectShow enumeration
  showed `FLUXFORM Camera (Windows Virtual Camera)` at 1280x720 RGB32/30 fps.
- ffmpeg captured `artifacts/vcam-proof/frame.png`, proving real media-source
  pixels reached a DirectShow receiver through the Frame Server bridge.
- A combined owner/writer kill test ended the ffmpeg receiver with device I/O
  invalidation after approximately 756 ms; no frozen post-death frame was
  captured. This is evidence for invalidation, not yet evidence that the
  independent heartbeat-black path meets the 500 ms target.
- A first separated host/writer test produced black frames throughout. Root
  cause identified: the media source probes the transport format exactly once
  at stream initialization, so a camera started before its writer is locked to
  the 1280x720 fallback forever and dimension-mismatched frames stay black.
  The production path (`src/VirtualCamera.cs`) creates the transport before
  spawning the camera host, so this ordering hazard does not affect it; it was
  a test-harness artifact.
- With production ordering (writer first, host second), a continuously
  connected ffmpeg receiver observed: live validation-pattern frames, true
  black (brightness 0.0) after the writer process was killed, and live frames
  again 136 ms after the writer restarted -- all in one receiver session.
  The watchdog black state is therefore proven transient and reversible, and
  receivers do not need to reconnect after producer death.
- Death-to-black latency with the original 500 ms watchdog threshold measured
  596 ms and 868 ms across two runs. Because the threshold itself consumed the
  entire 500 ms budget, the watchdog was tightened to 300 ms
  (`FLUXVCAM_WATCHDOG_MILLISECONDS`). With the production heartbeat cadence of
  100 ms, worst-case black emission is then approximately 200-300 ms after
  death plus one sample cadence.
- Final measurement with the tightened 300 ms build, instantaneous
  TerminateProcess death, production ordering, and a continuously connected
  ffmpeg/DirectShow receiver: kill-to-black 363.7-400.4 ms across five
  kill/restart cycles, median 389.5 ms -- all inside the 500 ms budget
  (`artifacts/vcam-proof/watchdog-final-measurement.json`). End-to-end pipeline
  depth during live streaming measured only 1-4 frames (33-133 ms) using the
  validation-pattern bar position as a clock, so the budget is dominated by
  the watchdog threshold itself, not buffering. Early measurements inflated
  by ~270 ms were traced to `taskkill.exe` spawn latency, a harness artifact;
  direct TerminateProcess reflects real crash/kill timing.
- The reader zeroes the destination buffer before its conditional copy, so a
  stale heartbeat can never re-emit the last live frame; the frozen-frame
  leak class is structurally excluded, not just timed out.
- Latent managed-writer defect fixed: the transport was opened with
  `FileMode.Create`, which truncates and fails with `ERROR_USER_MAPPED_FILE`
  while any receiver-side reader has the file mapped. It now mirrors the
  native writer's open-existing semantics.

## Required hardware evidence before this can be called a real device

1. Elevated install completes without regsvr32 access errors.
2. `FLUXFORM Camera` enumerates in Windows Camera, OBS, Chrome/Edge, Discord,
   Zoom, and Teams target versions selected by the owner.
3. Receiver opens negotiate the native session resolution rather than scaling
   or letterboxing.
4. Active receiver pixels match the clean-output transcript for normal live,
   held, passthrough/manual-camera, privacy-cut black, deadline black, worker
   death, explicit stop, and invalidation scenarios.
5. Kill-process tests measure the interval from producer death to black or
   invalidation. The design target is under 500 ms plus receiver sampling/
   buffering latency; measured evidence must distinguish transport watchdog
   latency from receiver buffering.
6. Simultaneous-consumer behavior is recorded. Frame Server camera sharing is
   platform-owned and may differ from a DirectShow filter.
7. DirectShow bridge visibility is proven rather than assumed.
8. Upgrade/uninstall while a receiver has the camera open is tested.
9. Multi-user/machine ACL behavior is reviewed. The proof transport path is
   machine-wide and current-user camera visibility does not by itself solve
   multi-user pixel isolation.
10. Service failure behavior is documented when Frame Server or Frame Server
    Monitor is stopped or crashes.

## In-process camera ownership (2026-12-10, post-proof productization)

The proof topology's separate `FluxformVcamCtl --host` camera-owner process is
retired.  FLUXFORM.exe now creates and starts the session virtual camera
in-process through `src/VirtualCameraHost.cs` (P/Invoke `MFCreateVirtualCamera`
from `mfsensorgroup.dll` plus full-vtable `IMFVirtualCamera` COM interop — the
`AddRegistryEntry`/`SendCameraProperty`/`CreateSyncEvent`/`CreateSyncSemaphore`
slots matter; a misaligned vtable presents as `E_INVALIDARG` from `Start`).

Consequences:

- **No orphan process can exist** — there is no separate process.  Process
  death invalidates the device in Frame Server (proven behavior), and the
  transport watchdog remains defense in depth beneath it.
- The `FLUXFORM_VCAM_CTL` environment hook is removed; the ctl binary remains
  proof/validation tooling only (`--write-only`, `--run`, manual `--host`).
- Ordering invariant preserved: the transport is opened before camera creation
  because the media source probes the format exactly once at activation.

Interop proof evidence (managed probe process, 2026-12-10): `MFStartup`,
`MFCreateVirtualCamera`, `Start` all hr=0; ffmpeg/DirectShow captured the
independent writer's validation pattern through the managed-process camera at
99.4% nonzero pixels in the first frame.

## Settings activation (2026-12-10)

The `FLUXFORM_VCAM=1` environment gate is replaced by a product preference:
Settings output page toggle "FLUXFORM Camera device", strict `virtual_camera`
round trip in `settings/heartlink.xml`, live sink registration/removal through
`ApplyVirtualCameraToggle` (idempotent sink add), and read-only unelevated
driver-install detection (HKLM CLSID InprocServer32 probe) driving honest
status copy.  The environment variable remains a development/harness override
only.  Authoring coverage: strict both-direction preference round trip arming
the product probe.

## Installer integration (2026-12-10)

 now performs the Frame Server / FrameServerMonitor
stop-copy-start window proven necessary when the media-source DLL is loaded,
and the Settings output page offers a one-click elevated install
(-verb relaunch — explicit UAC consent) whenever the driver is missing,
refreshing detection when the elevated process exits.  UAC cancellation is a
quiet no-op.  Remaining productization: add-on packaging in the publication
pipeline (SANCTUM allowlist decision), signing, and the receiver matrix.

## OPEN DEBUGGING: sink never writes in production (2026-12-10 late)

Live user test: preference persisted (`virtual_camera>true` in dist settings),
engine running, Clean Output open — yet transport.bin never opened (timestamp
stale) and the device never enumerates.  Bitmap-payload null-drop was found and
fixed (CopyPayload now snapshots via OutputComposition.BitmapToPackedBgr24,
stride width*3) but the transport STILL never opens.

NEXT SESSION — do these in order:
1. The sink/host `failure` field is written but NEVER surfaced — this is the
   diagnostic black hole.  Surface it first (Settings status line or a
   diagnostics log line) BEFORE theorizing; the answer is probably already
   sitting in it.
2. Verify sink registration actually happens: Studio.cs registers only inside
   the host-creation branch; if the output host is reused rather than created,
   registration may never run.
3. Check WriteEvent exception safety: transport.Open() or host.Start()
   throwing on the sink worker thread may kill the thread silently — queued
   events then drain into nothing.
4. Verify PackedBgr stride math against real bitmap frames (BottomUp bitmaps
   have negative stride semantics in LockBits — BitmapToPackedBgr24 correctness
   for production bitmaps is unverified end-to-end).

## Receiver proof and seqlock-patience fix (2026-12-10)

First real-consumer validation passed: Discord enumerates and displays the
camera at 1280x720 with correct video.  Initial heavy black flicker was root
-caused by live transport measurement: 2.7MB frame writes into the file-backed
mapping take ~6ms (18.8% duty cycle at 30fps) while the reader exhausted its
4x1ms seqlock retry patience mid-write and emitted black for every collision.
Patience extended to 40x1ms (pinned in verify_vcam.py); flicker eliminated.
Heartbeats were never implicated (max gap 92ms against the 300ms watchdog).

Diagnostic tooling lesson: the sink failure black hole cost a full day.  The
VcamDiag instrumentation (C:\ProgramData\FLUXFORMcam\diag.log) now
records sink construction, registration, first-frame geometry, drops with
format, transport open and host start; it named the mfplat/mfsensorgroup
import mismatch in one test cycle.

Install lessons: camera-manager applications (Camo, Snap Cam) hold virtual
-camera sessions open, which both locks the media-source DLL (blocking upgrades
even with FrameServer stopped) and can compete for the device.  The install
script now stops FrameServerMonitor FIRST, retries the copy window, and falls
back to versioned side-by-side install with registration repoint when the old
image cannot be overwritten.

Production bitmap frames were the reason nothing ever worked in-app: canonical
events carried null payloads tagged Bitmap until CopyPayload learned to
snapshot through OutputComposition.BitmapToPackedBgr24, AND the format
metadata initially kept saying Bitmap over converted bytes — a mismatch that
silently dropped every frame (both fixed, statically pinned).

## Known proof limitations — do not ship as final product behavior

- Split comparison is composed exactly at native resolution: reference columns
  left of the boundary, transformation right, no Studio overlay chrome. The
  composer is the shared canonical implementation in `src/OutputComposition.cs`
  with byte-exact regression coverage in `--authoring-test`.
- Identity transitions are canonical end-to-end: the revision/avatar-generation
  pre-swap gate is now window-independent, the veil derives from the pure
  transformation with the shared blur algorithm (raw passthrough/manual imagery
  veils as black, never blurred), and the crossfade composites pure-transformation
  frames with the same easing and durations as the window. Byte-exact veil and
  fade-endpoint regression coverage runs in `--authoring-test`. Remaining
  documented nuance: the sink derives its veil from the last canonical frame,
  which can differ from the window's veil source by at most one paint-coalesced
  frame; both are deterministic blurs of a recent pre-swap transformation.
- The managed proof launches `FluxformVcamCtl --host` as a separate camera-
  owner process. If FLUXFORM crashes, the watchdog still blackens, but an orphan
  host process may remain until sign-out/reboot. Final integration should use a
  first-party owner boundary or job-object lifetime management.
- CPU sample buffers are deliberate for the proof. GPU buffer interop and
  performance optimization are deferred.
- `Bitmap`-payload canonical events are currently not translatable by the sink;
  normal engine SHM/JPEG frames are covered.
- No Authenticode signing, installer UX, Settings UI, upgrade policy, release
  packaging, or receiver compatibility claim exists yet.
