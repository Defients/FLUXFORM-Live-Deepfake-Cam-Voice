# FLUXFORM optional virtual camera — Phase 0 decision record

Status: **Phase 0 direction recorded; Phase 1 canonical sink implemented; Phase 2 local proof implementation built, with elevated registration and receiver hardware validation still pending**  
Date: 2026-12-10  
Scope: Windows virtual-camera route selection, fail-closed leak analysis, add-on packaging direction, and the driver-independent Phase 1 sink design.

This document is a decision record, not a license clearance and not hardware validation. Phase 2 implementation/provenance status is recorded in `vcam/LICENSE-AUDIT.md` and `vcam/PHASE2-PROOF.md`; the MIT-derived proof media source now exists under `vcam/native`, but no elevated registration, receiver validation, release packaging, or final Settings integration has been performed.

## 1. Product law

The virtual camera is an output sink, never an input to the transformation or policy pipeline.

1. **Fail-closed parity.** It may emit exactly what the clean output emits: verified frames when live, held frames only under the active output policy, explicit passthrough/comparison frames only under their existing semantics, and black on privacy cut, deadline/stall expiry, worker death, apply/appearance barriers, explicit stop, and output invalidation.
2. **Death must not leak.** If FLUXFORM crashes, is killed, or otherwise stops writing, receivers must see black or device invalidation — never a frozen face. This is the controlling requirement for every implementation route.
3. **Portable tree stays portable.** The base portable tree must continue to run with no driver, no camera registration, no service, and no administrator launch. The virtual camera is an optional add-on in the spirit of VOXTRIX.
4. **License gate.** No driver code or binaries are vendored before their license/provenance story is recorded and approved with the same rigor as the SANCTUM artifact-rights process.
5. **Explicit states stay explicit.** Camera comparison, live-camera passthrough, and split comparison already mean that raw or partially raw video can reach the wire. If a virtual device is active, those states must remain visible in the Studio tally/status surface; the device must not make them quieter or less explicit.
6. **One-way consumption.** The sink must never influence worker provenance, revision acceptance, output policy, deadlines, holdability, Studio state, or clean-output rendering.

Owner direction already given for this Phase 0 document:

- use the **MF-first** recommendation;
- a **one-time elevated install** is acceptable for the optional add-on, while runtime use must remain unelevated;
- the device must be **independent of whether the clean-output window is open**;
- the first real device targets **Windows 11 modern receiver compatibility**, with no Windows 10 commitment.

These are product-direction inputs to Phase 0/1. They are not yet approval to implement or distribute a driver.

## 2. Confirmed local architecture facts

These facts were confirmed against the current tree and constrain the design.

- `src/CleanOutput.cs`: `OutputFrame` is the display-frame unit. `CleanOutputHost` owns an independent STA thread, a bounded latest-frame-wins pending slot, the video-delay queue, deadline expiry, privacy-cut retirement of queued frames, hold deadlines, identity blur transition state, and the actual clean-output window.
- `src/Engine.cs`: `DeliverClean(...)` is the single engine-side clean-output delivery point. Frames carry sequence, generation, revision, avatar generation, capture/deadline timestamps, provenance-derived passthrough/manual-camera flags, and optional paired split-reference pixels. `AttachCleanOutput` currently gives the engine a direct `CleanOutputHost` reference.
- `src/Studio.cs` and `src/Engine.cs`: holds are applied to the clean host through `HoldUntil(...)`; hard cuts use `ClearImmediate()`. Holdability and deadlines are policy-dependent and must not be reimplemented differently for a second consumer.
- `src/Portal.cs` `VideoSurface`: split comparison compositing, mirroring behavior, identity blur/fade presentation, frame expiry, and black/empty states are presentation logic, not independent worker semantics. The clean host disables the split overlay chrome, but it does show the raw/transformed split image when split comparison is armed.
- `--authoring-test` is the correct lightweight deterministic harness idiom for in-process state-machine proofs; replay harnesses are the correct second layer for real engine behavior.

## 3. Implementation routes considered

### 3.0 Route comparison summary

| Route | Install/admin requirement | Receiver reach | Crash/stale-buffer posture vs. death law | License/redistribution posture | Implementation cost | Disposition |
|---|---|---|---|---|---|---|
| Windows 11 `MFCreateVirtualCamera` | One-time elevated machine-wide COM registration; runtime unelevated; no kernel signing | Best modern coverage: MF/UWP/Camera app plus expected DirectShow bridge, subject to hardware proof | Can comply: Frame Server-hosted source outlives producer and can enforce heartbeat-black; device invalidation is defense in depth, not the sole proof | Microsoft reference sample is MIT; FLUXFORM transport/watchdog first-party | Highest user-mode cost: full MF source/stream/COM/service behavior | **Recommended primary** |
| DirectShow source filter | Elevated machine-wide registration for robust path; x64+x86 binaries; runtime unelevated | Strong legacy desktop reach; no pure MF/UWP/Camera-app visibility; Teams/browser behavior version-dependent | Can comply only with first-party heartbeat-black logic; existing implementations often repeat or retain final imagery | MIT references exist, but OBS is GPLv2 and softcam's unmodified inactive-source behavior is behaviorally disqualified | Moderate | Fallback only if receiver matrix requires it |
| Kernel AVStream driver | Mandatory administrator driver install; Hardware Developer Program/EV certificate plus attestation or HLK/WHCP signing | Broadest hardware-like device reach | Strong platform control but not sufficient alone: driver survives producer death and still needs heartbeat/black protocol | MS-PL sample available, but driver distribution process dominates | Highest cost and highest system risk | Rejected |
| OBS virtualcam/protocol reuse | Requires OBS or OBS-derived installation/admin registration | DirectShow-only on Windows | Repeats stale frames briefly in some loss paths; placeholder architecture does not meet strict law | GPLv2 blocks vendoring/derivation | Low if reused, but unacceptable | Rejected |
| Frame Server custom source + stub driver | Driver package and trusted installation/signing path | Strong platform integration | Same explicit watchdog burden plus driver lifecycle complexity | Microsoft docs/sample path, but driver burden remains | High, with driver signing | Rejected |
| Commercial virtual-camera SDK | Vendor installer/licensing; often elevated registration | Usually DirectShow-first, vendor-dependent | Closed-source crash and stale-frame behavior cannot be proven locally | Unreviewed proprietary redistribution terms | Low engineering cost, high legal/procurement cost | Rejected pending separate owner/counsel decision |

### 3.1 Windows 11 Media Foundation virtual camera — recommended

`MFCreateVirtualCamera` creates a virtual camera backed by a user-mode custom Media Foundation media source. Microsoft documents a minimum client of Windows build 22000. The camera can have session or system lifetime and current-user or all-users access. Default category registration includes the normal camera/video/capture categories; this is what allows the device to be treated as camera-like across the Windows camera stack.

**Install/admin requirements**

- The media source is a COM DLL activated by Windows Camera Frame Server. In practice that DLL must be registered machine-wide under HKLM and installed in a location readable by the Frame Server service accounts. This means a one-time elevated install/registration step.
- Creating a current-user virtual camera does not itself require all-users elevation, but that does not remove the COM registration requirement. MSIX/per-user COM redirection is currently not a complete solution because Frame Server does not see it as the activating service.
- Runtime use after installation can be unelevated.
- No kernel driver package, WHQL submission, attestation signing, or EV driver-signing program is required. Ordinary Authenticode signing remains a distribution/trust decision, not an API requirement.

**Receiver compatibility**

- This is the only user-mode route with first-class Media Foundation visibility, including the Windows Camera app and other MF/UWP-style consumers.
- When registered under the video/capture categories, frame-server cameras are also expected to bridge into DirectShow enumeration. Independent implementer reports and the original API investigations show MF-created cameras appearing in both MF and DirectShow consumers.
- This must still be hardware-proven per receiver. Receivers enumerate and open cameras differently, and frame-server cameras behave like real cameras for shared/exclusive control. A DirectShow filter can often be instantiated independently in every consumer; an MF camera may expose real-camera-style sharing semantics. Whether simultaneous preview plus receiver use is acceptable must be measured.
- Frame Server and Frame Server Monitor may be stopped/manual on machines without physical cameras. Install and diagnostics must handle service state honestly rather than treating camera creation failure as a FLUXFORM pipeline failure.

**Death/stale-buffer behavior**

This route can satisfy the death invariant, but only with an explicit heartbeat design:

- The media source runs in Frame Server, outside FLUXFORM.exe. Therefore it can survive FLUXFORM's death and independently enforce freshness.
- Every emitted sample must be produced from a controlled black buffer unless the producer heartbeat is fresh and the frame's output state permits content.
- The heartbeat must be written by FLUXFORM independently of frame cadence. Merely checking whether the last video frame counter advances is insufficient during legitimate holds.
- Session-lifetime camera shutdown/removal should invalidate active receivers where Windows honors that path, but Microsoft documents disposal/`Shutdown()` behavior rather than every possible abrupt process-death path. Device invalidation is therefore a second layer, not the primary proof.
- If Frame Server itself crashes or stops, receiver behavior is platform-owned device failure; FLUXFORM cannot do better than black/invalidation and must not attempt a user-mode fallback that bypasses the output contract.

**License position**

Microsoft's `Windows-Camera` virtual-camera sample is MIT-licensed. It is a viable reference or derivation candidate after file-level audit and attribution. This is materially better than the GPLv2 OBS implementation. The sample is complex and includes functionality FLUXFORM does not need; the implementation should use only the minimal media-source/activation pattern, with first-party frame transport and watchdog logic.

**Implementation cost and risk**

Highest of the user-mode routes, because the product must implement correct `IMFMediaSource`/`IMFMediaStream2` behavior, COM activation, media type negotiation, sample lifetime, Frame Server service interactions, cross-session frame transport, and install/uninstall ordering. This cost is accepted in exchange for modern receiver coverage and avoidance of kernel signing.

### 3.2 DirectShow user-mode source filter — fallback/secondary only

A DirectShow source filter is a COM object registered in the video input device category. Receiver applications load the filter in-process; a producer application writes frames through shared memory or another IPC mechanism.

**Install/admin requirements**

- Official filter registration through `IFilterMapper2` is machine-wide and requires elevation. OBS, UnityCapture, softcam, and PowerToys all converged on elevated registration.
- Per-user registration experiments exist, but they are not the robust supported path and can depend on undocumented category registry layout. They are not a basis for the product.
- Both x64 and x86 builds are needed for broad legacy receiver coverage because the consumer process loads the DLL directly. Runtime use is unelevated after registration.

**Receiver compatibility**

- Good for DirectShow consumers: OBS as a receiver, Zoom, Discord/Electron-style applications, many browsers/WebRTC paths, and legacy desktop applications.
- Invisible to pure Media Foundation consumers, including the Windows Camera app and UWP/packaged applications. New Teams compatibility has been inconsistent in the field and cannot be promised.
- Chromium/Firefox behavior is version-dependent and has changed over time; receiver validation is mandatory.

**Death/stale-buffer behavior**

The architecture can satisfy the invariant because the filter survives in the receiver process after the producer dies and can monitor a heartbeat. However, this is not automatic:

- Shared memory can remain mapped by the receiver after producer death, so the last face pixels are still physically visible to the filter unless the filter actively refuses them.
- OBS's implementation uses a shared ring and duplicate-frame detection that can repeat the last frame briefly before falling back to a placeholder. That is not strict enough for FLUXFORM.
- softcam implements bidirectional heartbeat monitoring, but its current inactive-source behavior intentionally saves and repeats a darkened last image as a placeholder. That is a direct leak under FLUXFORM law. The unmodified library is therefore disqualified even though it is MIT-licensed.
- A compliant first-party implementation would zero the output sample immediately on heartbeat loss and never use stale content as a placeholder.

**License position**

- OBS virtualcam: GPLv2; reject for vendoring or derivation.
- softcam: MIT; useful architecture/reference, but must not be used unmodified because of the darkened-last-frame behavior. Its DirectShow base-class provenance must be independently verified before any reuse.
- UnityCapture: MIT; useful reference.
- historical PowerToys Video Conference Mute: MIT, but deprecated partly because virtual-camera hardware/receiver/testing complexity was high. Useful as a warning, not as a shortcut.

**Disposition**

Keep as a possible later compatibility fallback if hardware validation shows MF-created cameras do not reach a required receiver. Do not make it the first implementation under the approved Windows-11-modern scope.

### 3.3 Kernel-mode AVStream/virtual camera driver — rejected for this product phase

A kernel streaming driver can present the most hardware-like device across all capture APIs. Microsoft's AvsCamera sample is MS-PL licensed and technically relevant.

It is rejected because:

- installation requires administrator/driver installation by design;
- modern Windows kernel drivers require Microsoft signing through the Hardware Developer Program, with an EV certificate and attestation or HLK/WHCP process for serious distribution;
- kernel code creates system-crash and security exposure disproportionate to an optional output sink;
- the driver still does not solve the leak invariant by itself. It continues running after FLUXFORM dies and therefore still needs a robust userspace heartbeat/black protocol;
- install, upgrade, uninstall, and receiver compatibility testing become substantially heavier than the MF user-mode route.

### 3.4 OBS virtual camera or OBS shared-memory protocol — rejected

The existing user workaround already uses OBS window capture plus OBS virtual camera. Reusing OBS's device would not remove that dependency in a product-clean way.

Additional blockers:

- OBS is GPLv2. Vendoring or deriving its virtualcam code is incompatible with the repository's current Apache-2.0 first-party posture without an explicit license strategy.
- The shared-memory layout is an OBS implementation detail, not a stable product interface.
- Its queue/filter behavior can repeat stale frames briefly after producer loss before falling back to placeholder output, violating the strict frozen-face prohibition.
- It remains DirectShow-only on Windows.

A user may still choose the existing OBS workflow independently; FLUXFORM just must not build the feature on it.

### 3.5 Frame Server custom media source with stub driver — rejected

Microsoft documents a separate Frame Server custom-media-source model for nontraditional cameras. That route requires a driver package with a stub driver for trusted installation and PnP/device-interface registration. It therefore reintroduces driver-package vetting/signing and installation cost without benefit over `MFCreateVirtualCamera` for this feature.

### 3.6 Commercial virtual-camera SDK — rejected pending separate procurement review

Commercial SDKs advertise DirectShow virtual camera/microphone components, but their redistribution fees/terms, closed-source crash behavior, update provenance, and artifact-rights posture are not currently reviewed. They also do not obviously solve the Media Foundation visibility gap. No procurement or vendor dependency is proposed.

## 4. Recommended route

Implement the optional device as a **Windows 11 Media Foundation virtual camera** with these properties:

1. **Optional add-on only.** Base portable FLUXFORM neither requires nor detects a hard dependency on it.
2. **Install-time elevation only.** A deliberately scoped installer/registrar registers the native media-source COM class machine-wide and installs it in a service-readable location. Runtime operation is unelevated.
3. **Current-user, session-lifetime camera.** Prefer the narrowest lifetime/access scope that satisfies the product. Do not create an all-users persistent system camera without a separate owner decision.
4. **First-party watchdog.** Black unless the FLUXFORM producer heartbeat is fresh. Device invalidation is defense in depth, not the sole mechanism.
5. **x64 first.** Match the product's Windows x64 runtime. ARM64 is a separate owner decision because the media source is native and architecture-specific.
6. **No kernel component.** Any design drift back toward a kernel driver requires restarting the owner approval process.
7. **No OBS/GPL dependency.** Use MIT-licensed Microsoft/sample material only after file-level rights review, or write the implementation first-party.

## 5. Phase 1 driver-independent design

Phase 1 is required before any real device. Its purpose is to create the canonical output event stream and permanent parity regression net.

### 5.1 End-state fan-out

```text
Engine.DeliverClean(...)
        |
        v
ProgramOutputSequencer        owns delay queue, present epochs,
        |                     deadline expiry, hold extension,
        |                     privacy-cut retirement, black events
        |
        +----------------> CleanOutputHost renderer
        |
        +----------------> IProgramOutputSink[]
                              |- in-process recording fake sink
                              |- later native virtual-camera writer
```

The sequencer is extracted/shared rather than copied. It is the only place where output timing semantics live. The clean-output window becomes one renderer; the virtual camera becomes another. This is required by the owner direction that the virtual device work while the clean-output window is closed.

### 5.2 Canonical event contract

Design-only sketch, not yet implementation:

```csharp
internal enum ProgramOutputEventKind
{
    Present,
    HoldUntil,
    Black,
    Reset
}

internal enum ProgramOutputBlackReason
{
    None,
    Startup,
    PrivacyCut,
    DeadlineExpired,
    WorkerDeath,
    WorkerError,
    ApplyBarrier,
    ExplicitStop,
    OutputClosed,
    Invalidated
}

internal interface IProgramOutputSink
{
    // Nonblocking handoff. Implementations enqueue immutable data and return.
    void OnProgramOutputEvent(ProgramOutputEvent outputEvent);
}
```

`ProgramOutputFrame` should be an immutable native-resolution snapshot carrying:

- BGR24 pixels, width, height, stride;
- sequence, generation, revision, avatar generation;
- capture and deadline QPC values;
- held, tracking-passthrough, manual-camera/comparison flags;
- paired split-reference pixels and pairing metadata when present;
- split position/state needed for native-resolution composition;
- identity-transition state needed for blur/fade composition;
- provenance classification already consumed by the host — never new authority.

The event stream must be explicit about black transitions. Sinks must not infer privacy cuts or deadline expiry independently.

### 5.3 Fan-out point relative to existing behavior

The canonical point is **after** the video-delay queue, present-epoch invalidation, identity pre-swap gating, and output deadline/hold decisions, but **before** the clean host's STA latest-frame-wins paint coalescing. In other words, the sink proves the same output sequence accepted for program presentation, not the accidental subset that happened to win a particular desktop paint race.

This distinction matters: clean-window paint coalescing is a rendering optimization, not output-policy semantics. The virtual camera must not inherit STA congestion, and the regression proof must compare canonical accepted output rather than desktop paint scheduling noise.

### 5.4 Composition parity

The device must emit semantic program pixels, not Studio UI and not window-dependent scaling.

A shared native-resolution composer is required for:

- ordinary verified/manual/passthrough frames;
- split comparison: raw reference on the left and transformed output on the right, using the same position and pairing rules as the clean output; clean output does not include Studio-only divider labels/chrome;
- identity transitions: blurred previous transformation while the barrier is outstanding, followed by the same fade semantics to the first verified post-switch frame;
- mirror behavior exactly as the clean output defines it (the clean host does not inherit arbitrary Studio preview mirroring);
- black when expired or cleared.

The composer should be extracted from or shared with `VideoSurface` rather than duplicated. Pixel-level authoring tests must cover raw-left/transformed-right orientation, mirror behavior, stale-reference rejection, identity blur, fade completion, and black state. If exact fade parity proves impractical because it is currently paint-clock-driven, that is a design defect to resolve in Phase 1, not something to hand-wave in Phase 2.

### 5.5 Threading and backpressure

- The engine reader thread remains the upstream producer and must never wait on a sink.
- Sink handoff is immutable and nonblocking. Real sinks may queue bounded work for their own writer threads.
- A sink failure can disable that sink but must never blacken, delay, or alter clean output. Fail-closed is a property of the device output, not permission for a sink fault to damage the application.
- Queues use latest-frame-wins/drop-oldest semantics appropriate to real-time video. Black/control events must not be dropped behind stale frame floods.
- Memory must be bounded explicitly. Immutable native-resolution frames are large; delay and sink queues need byte/count budgets at least as strict as the current clean-output delay queue.

### 5.6 Recording fake sink

The Phase 1 proof sink is an in-process deterministic transcript recorder. For each event it records at minimum:

```json
{
  "kind": "present|hold|black|reset",
  "sequence": 123,
  "generation": 1,
  "revision": 4,
  "avatar_generation": 1,
  "capture_qpc": 0,
  "deadline_qpc": 0,
  "held": false,
  "passthrough": false,
  "manual_camera": false,
  "split": false,
  "identity_transition": false,
  "width": 1280,
  "height": 720,
  "pixel_sha256": "...",
  "reason": "none|privacy_cut|deadline_expired|..."
}
```

The transcript comparison includes ordering and metadata, not just pixel hashes. For black frames, pixel proof must show all-zero content; for holds, pixel proof must show the same pixels as the last eligible verified frame; for passthrough/comparison, flags and warning-state propagation must be explicit.

### 5.7 Validation harness plan

Phase 1 adds deterministic `--authoring-test` coverage using synthetic frames and a controllable clock where practical. Required cases:

1. live verified frame reaches clean host and fake sink with identical pixels/metadata;
2. JPEG fallback and SHM/BGR forms normalize to the same canonical content;
3. video delay holds a frame until due and shifts its freshness deadline exactly as the clean output does;
4. Balanced never extends the original capture deadline and blacks at expiry;
5. Continuity holds only to its bounded deadline and then blacks;
6. Persistent and Adaptive hold without deadline expiry but still black on hard invalidation;
7. Strict blacks immediately for a holdable state;
8. privacy cut retires frames still in the video-delay queue — no post-cut resurrection;
9. worker death/error/explicit stop/apply barrier produce black events in order;
10. stale generation, revision, avatar-generation, non-increasing sequence, and expired frames never reach either output;
11. zero-face passthrough and adaptive frames preserve their explicit flags;
12. manual camera comparison reaches both outputs as an explicitly classified state;
13. split comparison pairs only same-capture references, rejects stale references, and composites raw/transformed in the correct orientation;
14. identity blur hold, fade completion, rejection persistence, and recovery match the existing transition contract;
15. a blocked/slow/failing sink cannot stall the engine reader, clean-output STA thread, or Studio UI;
16. sink queues remain bounded under delayed video plus high frame-rate input.

A second integration pass should attach the fake sink during existing replay harnesses (`--test`, `--identity-transition-test`, `--alpha2-test`, and eventually `--beta-test`) and compare transcripts across real blackout/hold phases. `--authoring-test` remains the fast permanent regression net.

A static verifier in the `tests/verify_*.py` idiom should pin architectural invariants: no sink mutation of policy/provenance logic, one-way fan-out, no vendored driver artifacts before approval, and no unreviewed third-party virtual-camera source.

## 6. Phase 2+ real-device sketch

Only after owner approval of this document and successful Phase 1:

1. Build the native media-source DLL from audited first-party/MIT-reference code.
2. Implement the smallest correct Media Foundation source/stream surface; do not copy unrelated camera-wrapping/sample features.
3. Choose and validate cross-session frame transport. Named kernel objects may cross session/object-namespace boundaries poorly in Frame Server scenarios; implementer reports favor file-backed shared memory, but the chosen mechanism must be proven on the target matrix rather than assumed.
4. Use a small fixed number of frame slots with seqlock-like integrity protection. Readers must detect torn frames and treat them as invalid/black, never display partial content.
5. Write an independent producer heartbeat at a fixed cadence. Include process identity/start token, output generation, and monotonic timestamp so a recycled PID or stale file cannot revive old frames.
6. The media source outputs black unless heartbeat freshness and output-state freshness are both valid. Once blacked, it must never reuse pre-black pixel storage.
7. On graceful shutdown, write a terminal black/invalidate state before closing the camera object.
8. Kill-process tests are mandatory: terminate FLUXFORM.exe while a receiver is consuming the device and prove black/invalidation within the owner-approved watchdog deadline.
9. Validate upgrade/uninstall ordering. Frame Server can keep the media-source DLL loaded; replacement must not leave a half-registered camera or require a reboot silently.
10. Validate receiver matrix on real hardware: OBS, Discord, Chrome/Edge, Zoom, Teams, Windows Camera, plus any owner-selected receiver. Record single-consumer and simultaneous-consumer behavior.

No audio is part of this feature. VOXTRIX/virtual-cable routing remains a separate output path.

## 7. Packaging and lifecycle direction

The add-on should mirror VOXTRIX's separation philosophy:

- separate optional archive/install payload;
- base portable tree detects absence and continues unchanged;
- no base-install elevation prompt;
- explicit install/uninstall actions with deterministic preflight and rollback;
- uninstall removes the virtual camera instance, COM registration, installed native binaries, and writable transport state;
- upgrade refuses silent partial replacement when Frame Server has the old DLL loaded;
- artifact inventory and rights metadata are updated before packaging;
- the portable tree never writes machine-wide state by itself.

### 7.1 Detection contract

Detection should be a read-only probe, in the same spirit as the VOXTRIX add-on contract:

1. honor an explicit development/test root override such as `FLUXFORM_VCAM_ROOT` before any machine-wide install location;
2. probe for the expected native payload and registration state without loading or starting the camera as a side effect;
3. distinguish at least `Not installed`, `Installed but registration incomplete`, `Installed but runtime incompatible`, `Available`, `Active`, and `Failed closed`;
4. never treat an absent add-on as product corruption;
5. present an actionable owner-controlled install/repair action only when the operator opts in;
6. never launch elevated registration merely because FLUXFORM starts or Settings › Output opens.

Settings › Output and the first-run wizard should describe the device as optional and separate from the existing OBS Window Capture path. While a device is active, the Studio tally must carry the same explicit comparison/passthrough warnings and should expose enough device status to prevent a hidden camera sink from silently changing the operator's risk posture.

Open design choice: whether the elevated registration step is invoked from the existing INITIATRIX installer family, a separate small add-on installer, or a user-confirmed elevated helper launched from Settings. This is a packaging decision, not a reason to weaken the runtime boundary.

## 8. License and provenance plan

Before any implementation code or binary is vendored:

| Candidate artifact | Current engineering assessment | Required action |
|---|---|---|
| Microsoft `Windows-Camera` VirtualCamera sample | MIT | file-level audit; preserve license/notice; classify in `docs/sanctum/ARTIFACT_RIGHTS.json` before use |
| Microsoft/WIL or other build-time support dependencies | unreviewed here | audit before acquisition; prefer no unnecessary dependency |
| softcam | MIT but behaviorally disqualified unmodified | reference only unless owner approves a fork that removes inactive-image retention; audit base-class provenance |
| UnityCapture | MIT | optional reference only; audit before reuse |
| historical PowerToys VCM | MIT | optional reference only; note deprecation/testing lessons |
| OBS virtualcam | GPLv2 | do not vendor, derive, or link |
| Windows driver samples / AvsCamera | MS-PL | irrelevant unless kernel route is reopened |
| commercial SDKs | unreviewed/proprietary | excluded unless owner starts procurement/counsel review |

Any reuse must update third-party notices, the SBOM/artifact-rights ledger, publication scanning rules, and release inventory. Hash-pinned binaries need byte-exact provenance just like the existing restoration and voice artifacts.

## 9. Owner sign-off checklist before driver work

The following decisions remain before Phase 2 implementation:

1. **License-use decision.** Approve MIT Microsoft sample-derived implementation with attribution, or require a clean-room first-party implementation.
2. **Installer shape.** INITIATRIX-integrated optional component versus separate virtual-camera add-on installer versus elevated in-app helper.
3. **Writable transport location and ACLs.** Choose a secure current-user/machine boundary that Frame Server can read without exposing frames to unintended users.
4. **Resolution/framerate contract.** Native session format with device recreation on changes, or fixed receiver format with scaling/letterboxing. This affects exactness, CPU cost, and receiver reconnection behavior.
5. **Watchdog deadline.** Choose the maximum tolerated black/invalidation delay after producer death. Engineering recommendation: no worse than the existing visual freshness envelope, with a target under 500 ms.
6. **Receiver matrix and concurrency.** Owner-approved required receivers and whether simultaneous preview+receiver use is launch-blocking.
7. **Device identity.** Product-facing camera name and whether absence/unavailability is preferable to an always-enumerated black device before a session starts.
8. **Architecture support.** x64-only initial release or ARM64 inclusion.
9. **Authenticode signing.** Continue unsigned public-preview posture or require signed native binaries/installer for this add-on.
10. **Compatibility fallback.** After hardware validation, decide whether a DirectShow backend is justified for any required receiver. Do not build it preemptively.
11. **Release classification.** Decide whether the first device ships as experimental/public preview and what warnings the first-run wizard and Settings › Output must carry.

## 10. Required Phase 2 unknowns to hardware-prove

These are not assumed in the recommendation:

1. whether abrupt producer-process death invalidates a session-lifetime MF camera promptly, and in which receiver applications;
2. real receiver visibility through the DirectShow bridge, especially OBS/Discord/Chrome/Teams on the owner-supported Windows builds;
3. shared/exclusive-control behavior when two applications open the MF virtual camera;
4. Frame Server object-namespace and file-mapping behavior for the chosen transport;
5. service behavior on camera-less machines and after Frame Server restarts;
6. media type negotiation and CPU cost at the target resolution/framerate;
7. upgrade/uninstall behavior while a receiver or Frame Server has the media source loaded.

## 11. References

Primary Microsoft documentation:

- `MFCreateVirtualCamera`: https://learn.microsoft.com/en-us/windows/win32/api/mfvirtualcamera/nf-mfvirtualcamera-mfcreatevirtualcamera
- `IMFVirtualCamera`: https://learn.microsoft.com/en-us/windows/win32/api/mfvirtualcamera/nn-mfvirtualcamera-imfvirtualcamera
- `IMFVirtualCamera::Shutdown`: https://learn.microsoft.com/en-us/windows/win32/api/mfvirtualcamera/nf-mfvirtualcamera-imfvirtualcamera-shutdown
- `MFVirtualCameraLifetime`: https://learn.microsoft.com/en-us/windows/win32/api/mfvirtualcamera/ne-mfvirtualcamera-mfvirtualcameralifetime
- `MFVirtualCameraAccess`: https://learn.microsoft.com/en-us/windows/win32/api/mfvirtualcamera/ne-mfvirtualcamera-mfvirtualcameraaccess
- Frame Server custom media source: https://learn.microsoft.com/en-us/windows-hardware/drivers/stream/frame-server-custom-media-source
- DirectShow capture-device overview/legacy notice: https://learn.microsoft.com/en-us/windows/win32/directshow/about-video-capture-devices
- Kernel-mode code signing policy: https://learn.microsoft.com/en-us/windows-hardware/drivers/install/kernel-mode-code-signing-policy--windows-vista-and-later-
- Driver attestation signing: https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/code-signing-attestation
- AvsCamera sample: https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/avscamera/

Source/license references inspected during Phase 0 research:

- Microsoft Windows-Camera repository, MIT license: https://github.com/microsoft/Windows-Camera
- Microsoft Windows-Camera VirtualCamera sample: https://github.com/microsoft/Windows-Camera/tree/master/Samples/VirtualCamera
- OBS Studio, GPLv2: https://github.com/obsproject/obs-studio
- OBS virtualcam source: https://github.com/obsproject/obs-studio/tree/master/plugins/win-dshow
- softcam, MIT: https://github.com/tshino/softcam
- UnityCapture, MIT: https://github.com/schellingb/UnityCapture
- PowerToys, MIT; Video Conference Mute deprecation context: https://github.com/microsoft/PowerToys
- Windows-driver-samples, MS-PL: https://github.com/microsoft/Windows-driver-samples

Compatibility statements in this document are engineering assessments from documentation and implementer reports, not substitute for the required receiver hardware matrix.
