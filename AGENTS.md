# FLUXFORM agent notes

## Live-show operator surface (2026-12-10)

- **Privacy cut (Ctrl+M)**: `privacyCut` in `StudioSurface.cs` — blacks the clean output and silences program voice together without disposing the visual worker or voice host. Engagement calls `output.ClearImmediate()` (retires the video-delay queue, so playback cannot continue for the delay depth) and disarms `manualCameraBypass`/`splitCompareArmed` — a release that could re-expose raw camera would void the panic semantics. Clean-output suppression has TWO owners (apply-barrier debounce, privacy cut); never assign the engine flag directly — `RefreshCleanOutputSuppression()` recomputes it from both causes. Program voice silence is `voiceOutputMute || privacyCut` effective at the two fan-out dispatch sites in `VoiceWorkspace.cs` only — the persisted preference and identity acoustics are never rewritten by a cut. Session-scoped: `Stop()` resets it. `--test` carries the in-process proof (delay-queue retirement, worker survives, verified-frame-only release).
- **Named hold refusals**: the worker emits granular states — `Multiple faces in frame` is distinct from the generic `No verified face replacement` (which intentionally remains for single-face unverified/stale-inference cases). The holdable-state classification lives in FOUR places that must stay in sync: `Engine.cs` reader thread, `Engine.cs` `SetOutputPolicy`, `Studio.cs` `holdable`, plus the presentation mapping in `StudioSurface.cs`. `Shell.cs SessionStatePrefixes` must cover any new status strings or they become toast noise.
- **Warm visual restart**: proven worker death relaunches in place (budget `Portal.WarmRestartMax = 2`, reset only by a verified frame — a crash loop exhausts exactly the budget). Output is black with no held frame across the process boundary; the relaunched worker's first verified frame is the first thing back on the wire. Harnesses pin `WarmRestartMax = 0` where they need death-is-final; termination sites otherwise observe death as the engine reference CHANGING (`!ReferenceEquals`), never `engine == null`.
- **Identity-local blemish maps**: manual target stores key by identity id under `settings/blemish-targets/<guid>.json`; the unsaved look keeps legacy `settings/blemish-targets.json`. The key rides every Apply/blemish command as `identity_key` (parser-threaded in `portal_worker.py` — new command fields must be added to BOTH the allowed-field set AND the rebuilt return dict, and validation is `type(x) is not str` style). Resolution is `heartlink.blemish_store_for_key` — hex+dash sanitizer cannot escape the settings tree. `cosmetrix.set_blemish_store_path` drops the live engine for lazy reconstruction (targets persist eagerly, so nothing applied is lost) and discards undrained clicks. `verify_shm_protocol.py` carries the two-identities-two-files proof.
- **Camera rigs**: named machine-local driver-value snapshots in `settings/camera-rigs.json` (HYBRATRIX panel). Applied only by explicit operator action through the same `restore` op as "Restore previous settings" — never by identity apply or cue fire. Device mismatch refuses (driver units are not portable across endpoints). The capture flow routes a fresh `snapshot` op response via `rigCaptureRequested` — the first-snapshot slot is reserved for session restore.
- **Sync starting point**: "Suggest video delay" beside the sync clicks sets `CleanOutputHost.VideoDelayMs = round(voice_latency_ms + voice_output_delay_ms)` clamped 0–5000 — in-process measurement only, receiver encode latency excluded, sync clicks remain the final authority. Pure arithmetic in `VoiceSuggestedVideoDelayMs` for the authoring-test table proof.
- **Clean-output window bounds**: remembered statically like `VideoDelayMs`, persisted as `clean_output_x/y/w/h` preferences, clamped to intersecting screen area on restore.
- **Unsaved-draft semantics (`Dirty`)**: voice and acoustics are only compared against the active identity when the identity MANAGES that domain (`Voice`/`Acoustics` non-null in the doc). Live voice/acoustic state an identity doesn't manage is orthogonal session state (persisted in preferences), never a draft deviation — do not reintroduce a presence-mismatch clause. The synthetic demo's canned sculpt (`jaw_width`/`eye_height` when all geometry is neutral) is an engine-apply overlay in `Studio.cs` `Start`, never a write into `geometry`/`saved`.

- **Ambient sound passthrough (Ctrl-independent voice toggle)**: opt-in session feature — blocks the host-side speech-absence gate proves voice-free pass through the conversion output UNCONVERTED so listeners hear real typing/clicks/room sound. Architecture: `voxtrix-neural/src/ambient.rs` classifies every conversion block in the bridge thread with a dedicated nnnoiseless instance used purely as a speech-probability sensor (measured: voice onsets hit prob 0.9+ inside one 10 ms frame, real key clicks never exceed ~0.38 — threshold 0.5, any voice frame in a block converts the WHOLE block, 600 ms hangover, fail-closed initial state). Whisper-hardened (P2-F): RNNoise measurably undersells whispered speech (no vocal-fold periodicity — leakprobe per-block probmax collapses to 0.01 on some blocks), so the gate adds envelope backstop evidence over a trailing 1 s window: syllabic depth BAND 0.5-1.5 (burst modulation like typing measures 2.3-2.6 and is rejected by the ceiling — the band shape, not the floor, is what keeps fast typing from false-closing the gate) conjuncted with rhythm concentration ≥ 0.6 in the 2-8 Hz syllabic band measured by integer-frequency Goertzel bins (integer bins are load-bearing: at the 1 s window length their Dirichlet nulls fall on integer offsets, so out-of-band modulation cannot leak in — the original half-integer bins measured worst-case leakage and nearly false-fired typing at 0.61-0.64). Evidence only ever moves the gate toward CLOSED — false positives cost realism, never privacy. `examples/leakprobe.rs` carries the corpus measurements every threshold rests on. The per-block decision rides wire protocol v2 at shared-memory offset 52 (`AMBIENT_OFFSET`); the version check is strict equality on both sides so host and worker can never disagree about whether raw audio may appear. The worker substitutes the input block itself — sample-aligned with what conversion would have produced, zero added latency — with a 10 ms in-block crossfade ramp; inference is SKIPPED in steady passthrough (input windows keep shifting so context stays warm) and pitch/SOLA continuity resets on the first conversion after a gap. Privacy posture: this deliberately narrows the fail-closed voice guarantee to the gate's classification accuracy — residual leak surface is noise-like speech the backstop cannot characterize (the syllabic evidence needs ~1 s of sustained modulation to fire, so very brief whispered fragments at onset can pass before closure) plus the irreducible floor: very steady monotone humming is acoustically identical to equipment hum (measured: perfectly invariant tones do NOT read as voice to RNNoise, drift 11 cents vs 165 for real vocal hum) and no classifier can separate them. It is therefore SESSION-ONLY state (`voice_ambient_passthrough` preference), never written into identity documents — an identity apply can never silently weaken voice protection, mirroring the OutputPolicy precedent. Default OFF. Operator honesty: telemetry carries `ambient_enabled/open/prob/passed_blocks` and the voice surface shows "AMBIENT PASSTHROUGH LIVE" exactly when raw room sound is on the wire. output_mute/privacy cut silence it like everything else (passthrough flows through the same downstream path, never around it). `tests/verify_ambient_passthrough.py` carries the substitution proof (sample-exact passthrough, conversion resume after gap); `examples/vadprobe.rs` in voxtrix-neural carries the classifier measurements the thresholds rest on. Known interaction: input conditioning (RNNoise noise suppression / AEC) runs BEFORE the neural link, so with `noise_suppress` enabled the passthrough carries the suppressed-render of the noise — the same signal conversion would have consumed; the classifier and the substitution always agree because both see the post-conditioning stream.

- **Privacy audit log**: `src/VoiceAudit.cs` writes session-scoped JSONL event rows (never audio, never PCM, never continuous telemetry — transitions only) to `diagnostics/voice-audit/voice-audit-<utc>-<pid>.jsonl` beside the exe. The writer holds the file with `FileShare.Read` and flushes per line, so readers — including in-process validation — must open with `FileShare.ReadWrite` (Windows sharing is bidirectional: the reader's share mode must permit the writer's access). Logged events are protection-relevant transitions: session start/end, conversion start/stop, engine/neural state changes, ambient gate open/close, output mute, privacy cut, worker restarts, model select/rename/migrate, tap capture boundaries. Rotation is count-bounded; the log must never land in release artifacts or publication manifests.
- **SIGNALTRUTH diagnostics**: the host forwards the serialized `signaltruth`/`opuscope` snapshots in `telemetry_json` (nine stage meters, nine timing lanes — counters/levels/percentiles only, no samples). `Voxtrix.cs` parses them into `VoiceTelemetry.Truth`; `VoiceStudio.cs` `VoiceTruthView` owner-draws the panel in the advanced tuning sheet. `--resonance-test` asserts the wire shape end-to-end in synthetic mode. Stage/timer indices are positional (raw=1, endpoint=5, total=7) — adding stages in the native crate is a protocol change that must update the client parsing and the harness assertions together.
- **probe_devices endpoint matrix**: host command, diagnostic-only, refused while the engine runs. Every endpoint probe runs on its own thread with a 6 s deadline because broken drivers can hang inside stream creation; a timed-out probe leaks its thread by design rather than blocking the control plane. Never call it in a loop or on a timer.
- **Voice block-frame parity (2026-12-12)**: `NeuralConfig::block_frames` (`link.rs`) and `calculate_block_frames` (`voxtrix-bridge`) must compute exactly what `rvc_worker.py` derives — the expression `ms/1000*sr/zc` evaluated in f64 with ties-to-even rounding (Python `round()`). The host previously computed it in f32 with ties-away, so a half-quantum `block_ms` (185 ms = exactly 18.5 zc units at 48 kHz; also 165/205/225/245 and any x.5 tie) produced 9120 request frames against the worker's 8640 — `block mismatch` killed the worker on the first block and the supervisor restart loop re-hit it until `conversion_failed`. Keep all three sites on the identical formula; `link.rs` carries a parity test (`block_frames_matches_worker_f64_ties_even`).

## CHRONOTRIX subject intelligence (2026-12-12)

- `chronotrix/subjects.py` is the single owner of identity logic (two-channel ArcFace + regional colour signature, scan cadence, re-acquisition, drift). `transform.py` only feeds it detections; `worker.py` audits and reports. New `Decision` values (`SCANNING`=9, `REVIEW`=10) are appended — never renumber, they are persisted in job caches.
- Never loosen identity thresholds from ArcFace numbers alone: two different stylised avatars measured 0.90 similarity. The appearance channel is what separates them; every constant is justified by the measurements in `tests/generated/subject-logic/`.
- Any edit to `worker.py`, `transform.py`, `subjects.py`, `media.py` or `restyle.py` changes the job fingerprint. Add the previous shipped hashes to a `*_PREDECESSOR` table in `worker.py`. `supports_snapshot` refuses predecessor jobs of Transform workflows when `transform.py`/`subjects.py` changed (their committed frames would not match), and admits the rest.
- `chronotrix/checksubjects.py` is the lightweight check adapter (detector + ArcFace only). Its wire header must stay `subjects.FRAME_REQUEST`; an 8-byte header once shifted every frame by 4 bytes and silently produced garbage detections.
- The first frame of a Transform session pays one-time GPU warmup (cuDNN autotune, tens of seconds up to ~3 minutes under GPU contention), so `TransformAdapter.frame` allows 300 s for the first exchange and 20 s afterwards.
- Never edit files under `vendor/dot` for experiments: `heartlink.stage` verifies all 117 audited files by hash and every Transform job fails at init if one differs. `dist` shares those files by hardlink, so a change there changes both.
- Proofs: `tests/verify_chronotrix_subject_logic.py` (pure logic, no GPU) and `tests/verify_chronotrix_subjects.py` (real GPU: moving subjects, cut, resume, foreground crossing with automatic re-acquisition).
- The live engine (`engine/heartlink.py`) still has its own single-face fail-closed model and does not use this tracker. Porting it changes live provenance and privacy semantics and needs an explicit owner decision.

## CHRONOTRIX broad input support / colorimetry (2026-12-22, v2.0.2)

- `media.video_profile` admits sRGB/HLG/PQ transfer functions, BT.601 matrices, BT.2020 wide gamut, 10-bit input and axis-aligned display rotation, and returns a `VideoProfile` carrying the conversion plan (`conversion`, `gamut2020`, `rotation`) — it still unpacks as `(width, height, scale)` with DISPLAY dims. Everything pixel-consuming flows through `media.to_bgr(frame, reformatter, profile)`; passing no profile means assuming BT.709 and is only valid in legacy test code.
- The BT.709 fast path is byte-identical to before (proven by `bt709-passthrough-byte-identical`) — conversion only affects inputs the old build REJECTED, so predecessor admission (`COLORIMETRY_PREDECESSOR` in worker.py) is safe for every workflow.
- **Conversion is hand-rolled numpy, never swscale**: in this PyAV build swscale does not distinguish BT.2020 from BT.709 matrices (cs 9 and cs 5 produce identical output), and its yuv→yuv range handling is unreliable (measured: the yuv444p16le path rescales even when src/dst ranges match; 8-bit yuv444p pass-through is exact only when src/dst ranges match). `_extract_planes` therefore reads frame planes manually and `_upsample_chroma_420` implements MPEG-sited chroma upsampling — every coefficient is visible and testable. Matrix decode, inverse transfer, gamut conversion, highlight compression and range expansion are all explicit numpy.
- Conversion cost: ~68 ms/frame at 720p threaded over 4 workers (`_CONVERT_POOL` — numpy releases the GIL; bit-exact across strip counts because every step is pointwise). Fine for transform/restyle (GPU-bound); restore/bypass of HDR sources is CPU-heavy — inherent to the input class.
- **Fixture-authoring trap**: the ffmpeg CLI corrupts untagged rawvideo yuv input even through mathematically lossless codecs (measured: solid values survive but complex scenes shift by up to 46/255 — some auto-inserted conversion). PyAV encoding with `qp 0` / x265 `lossless=1` and codec-context color tags set as ints BEFORE the first frame is bit-exact. `tests/verify_chronotrix_colorimetry.py` authors fixtures this way — ffmpeg CLI is only trusted to inject display-rotation metadata (`-display_rotation` input option + `-c:v copy`).
- Studio-swing chroma compression is AROUND THE CENTER — `(x-0.5)*224/255 + 128/255`, NOT `x*224/255 + 128/255` (the latter maps neutral grey to maximum saturation — cost an hour of debugging).
- sRGB phone footage (transfer iec61966-2-1, trc 13) is real — not all "weird transfer" files are HDR. HLG normalization maps diffuse white 0.265 → 1.0; PQ normalizes 203 nits → 1.0; highlights above 1.0 compress with a hue-preserving asymptotic rolloff — these are documented design choices, not spec.
- Rotation: raw int32 display matrix `[0,-65536,0,65536,0,0,0,0,1073741824]` = 90°, and `np.rot90(k=1)` (CCW) is correct for it — verified bit-exact against ffmpeg's own autorotated transcode (`rotation-matches-ffmpeg-autorotate`, max diff 0). Never call `video_profile` inside a decode loop — it probes the first frame and reseeks, nesting container iterators deadlocks.
- Run the proof with the dist runtime: `PYTHONPATH=artifacts/chronotrix/dev-deps dist/HEARTLINK/FLUXFORM/chronotrix/runtime/python.exe -B tests/verify_chronotrix_colorimetry.py --output <dir> --ffmpeg <path>` (system Python 3.15 cannot load the cp312 av binaries; `chronotrix-venv` does not exist in this workspace).
- Host surface: probe rows carry `conversion`/`rotation`; `RenderWorkspace.cs` shows tags in the stream dropdown (rotation-adjusted dims) and prepends the honest note ("HLG HDR source — tone-mapped to BT.709 SDR…") to the import status. `renderStreamNotes` is keyed by stream index string.
- Elapsed-time contract: the worker accumulates active seconds in `state["elapsed"]` inside `check()` (pause/cancel raise JobStopped first, so only real compute counts; persists across resume via save(); in-memory between saves so heartbeats stay fresh). `summary()` and heartbeats both emit `elapsed` (int seconds). The host (`RenderElapsedText`) extrapolates `mark + (TickCount - receipt)` for live states so the clock ticks every second via `renderClock` (1 s Timer gated by hero visibility); completed jobs show their final elapsed.
- Tooltip trap: native `ToolTip` placement FLICKERS on tiny controls near dialog/screen edges (show→overlap→MouseLeave→hide→reshow loop). Use `AdjacentTip.Attach` for any small affordance — it positions manually with working-area clamping. Documented in DesignSystem.cs near `AdjacentTip`.
- Line-ending trap: `worker.py` is uniformly CRLF, other chronotrix .py files LF (`.gitattributes` says LF for py — worker.py is the exception). Python-based edits must preserve endings: read binary, normalize, replace, re-encode. `src/*.cs` is CRLF. The C# is pre-C#-6 in practice — no `?.`/string interpolation in RenderWorkspace.

## First-run tip completion

- Actionable first-run tips are completion-dismissed: when the operator performs the action a tip teaches, the matching `CompleteTip` path fades the bubble and persists the id in `tips_seen`. Merely replacing a tip with another one must not mark it seen; completion still counts if the action happens while a replacement tip is visible.
- Picker teaching tips use `PopupTipSatisfied` plus `FadeOutAndCloseDetached` so a satisfied tip can re-owner to PORTAL and finish fading after its picker closes. Do not close those bubbles synchronously with the picker commit.
- `--authoring-test` carries the lifecycle proof: completion marks seen, replacement does not, detached picker fades finish after popup close, and harness preference writes stay isolated from the portable tree.

## Studio inspector disclosure motion

- Studio's Quick adjustments and Before / After bodies use MotionChannel-driven height transitions, not visibility-only snaps. A closing body remains visible while it clips inside its host and is hidden only when the channel completes; the quick-adjustment customization picker likewise remains composited during its shrink and is retired at completion. Static mode snaps immediately and Reduced follows the central motion timing.
- `--authoring-test` carries the intermediate-height, reversal-without-jump, dock-order, picker-retirement, row-travel and Static-mode proofs for these disclosures.

## Build

```powershell
powershell.exe -ExecutionPolicy Bypass -File ./Build.ps1
```

Build output is staged at `dist/HEARTLINK/FLUXFORM/FLUXFORM.exe` and the same build copies the Python worker files into `dist/HEARTLINK/FLUXFORM/engine/`.

## Output policy contract (2026-12-10)

- The default output policy is **Adaptive Live** for new/unset installations: `Engine.cs`, `Portal.cs`, `Preferences.cs` carry the fallback default; existing installs keep any explicitly saved preference, including Persistent.
- Holdable worker states are `Tracking lost`, `No verified face replacement`, `Multiple faces in frame`, `Stale camera frame` and `Waiting for CAMTRIX` — the latter two are the camera-stall states. The classification lives in the places the live-show section enumerates: `Engine.cs` reader-thread `holdableState`, `Engine.cs` `SetOutputPolicy`, `Studio.cs` `holdable`, plus the `StudioSurface.cs` presentation mapping, with `Shell.cs SessionStatePrefixes` covering every emitted string. The worker pipeline never goes wire-silent during capture stalls (the loop spins on capture timeouts, telemetry keeps flowing, and `black("Waiting for CAMTRIX")` is emitted when `cap.state != "streaming"`), so host-side stall handling is entirely state-driven — do not build wire-silence detection.
- Persistent semantics: every clean-output frame carries an unbounded deadline, and holdable states extend holds indefinitely; camera stalls therefore keep the last verified transformation on air until frames return. Startup before the first verified frame, worker errors/crashes, avatar-switch failures and appearance barriers still fail closed — hard invariants, do not relax without an explicit owner decision.
- Operator honesty: `holdReason` in `Studio.cs` tracks whether a hold is a camera stall or face loss; camera-stall holds present "Camera stalled · holding last frame" with an 8 s escalation offering Change camera/Stop. Face-loss holds present "Face lost · holding last frame".
- Harness consequences: `--test` and `--beta-test` pin `ApplyOutputPolicy(OutputPolicy.Balanced, …)` before their blackout-mechanics phases so they stay independent of the product default; `--studio-tour` asserts output HOLDS (non-black) across capture gaps and camera loss under the default.

## Adaptive Live output policy (2026-12-10)

- Sixth policy `Adaptive` (UI: "Adaptive Live", wire `"adaptive"`): the stream stays live whenever the per-frame detector proves ZERO faces in frame; a detected-but-unverified face holds the last output frame with Persistent-class unbounded semantics; hard invalidation still blacks. Residual leak surface = detector false negatives (a face the detector misses at frame edges or extreme angles) — documented to the user in the Settings copy; it is strictly narrower than Passthrough, which leaks during ANY tracking loss.
- Worker side (`engine/heartlink.py`): a runtime pipeline patch records `option._detect_faces` per frame BEFORE neotrix processing (0 = fresh detection found nothing, >=1 faces found, -1 = no fresh detection/cadence reuse — treated as unsafe). `offer()` passes the raw camera frame through only when `detected == 0` AND `adaptive_proven` is set; `adaptive_proven` latches on the first fully verified transformed frame (pixel-change proof) so a silently dead detector can never pass the real face through from startup. Passthrough frames reuse `PROV_TRACKING_PASSTHROUGH` end-to-end.
- Compositor side: Adaptive joins Persistent in every unbounded-hold/unbounded-deadline branch (Engine.cs DeliverClean + state-packet hold, Studio.cs preview hold chains, soft-revision hold), joins Passthrough in the three `ProvenanceAccepted` allowTrackingPassthrough call sites, and is exempt from the live-camera warning. Hold status text reads "… - adaptive hold"; live zero-face frames caption "Live camera — no face in frame".
- `--alpha2-test` validates the positive path end-to-end (replay occlusion windows are uniform zero-face frames): passthrough frames flow with sequence advancing, no held-frame marking, worker telemetry echoes the policy. The negative gates (face-present suppression, detection-unknown suppression, unproven startup) are pinned directly in `tests/verify_shm_protocol.py`; do not weaken them without an owner decision.

## Validation

Pass absolute Windows paths to the GUI validation modes. The worker process uses the portable tree as its working directory, so relative `dist/...` source paths are resolved again beneath that tree and can fail with misleading missing-file errors.

Representative commands from the repository root:

```bash
root=$(pwd -W)
./dist/HEARTLINK/FLUXFORM/FLUXFORM.exe --test \
  "$root/runtime/python.exe" \
  "$root/dist/HEARTLINK/FLUXFORM/vendor/dot/src/dot" \
  "$root/tests/generated/test.json"

./dist/HEARTLINK/FLUXFORM/FLUXFORM.exe --alpha2-test \
  "$root/runtime/python.exe" \
  "$root/dist/HEARTLINK/FLUXFORM/vendor/dot/src/dot" \
  "$root/dist/HEARTLINK/FLUXFORM/vendor/fluxrefine/rc3" \
  "$root/tests/replay_worker.py" \
  "$root/tests/generated/art0.png" \
  "$root/tests/generated/art1.png" \
  "$root/tests/generated/alpha2-test.json"
```

The focused identity/avatar visual-transition regression uses the same
eight-argument form with `--identity-transition-test` and a result path such as
`tests/generated/identity-transition-test.json`. It validates the blurred hold,
crossfade completion, rejection persistence, recovery, and explicit-stop black
fail-closed behavior without first depending on the broader alpha2 freshness
phases.

The heavier 720p60 scheduler/compositor regression uses the same eight-argument form with `--beta-test` and a different result JSON path.

PRISMATIX IV evidence harnesses (same eight-argument form unless noted):

- `--studio-tour … <out-dir>`: drives one complete Studio session through the
  normal controls on replay input — camera selection, face source, start,
  verified preview, edit-look edits, clean output, identity switch
  accepted/rejected, face loss, reconnecting, recovery, explicit stop with
  output open, camera loss, anatomy/live transitions — capturing the real
  window with PrintWindow into `<out-dir>/studio-tour.json` + PNGs.
- `--visual-audit <out-dir> <WxH>`: offline compositions for every destination
  and editor. `FLUXFORM_UI_SCALE=1.25|1.5` adds a labelled simulated-DPI
  layout factor on 100% displays (recorded as `scale_simulated` in the
  manifest). Set `FLUXFORM_FIXTURE_DIR` to the repository's `tests/generated`
  so the authorized art fixtures seed the audit identities — without it the
  populated-session and SYMMETRIX instrument compositions fall back to empty
  or procedural states. The SYMMETRIX before/after comparison cannot be
  evidenced through the audit's synthetic session (capture correctly refuses
  synthetic/demo input); the audit therefore composes the instrument offline
  through the real controller validation with constructed facts, alongside the
  in-situ empty and refusal evidence. `--spectrix-audit <out-dir> <WxH>`
  validates the anatomy mapping.
- `--voice-test <model-path-or-empty> <result-json>`: voice chain validation;
  set `FLUXFORM_VOXTRIX_ROOT` to the add-on tree when running from a build
  without the optional voice runtime. The verdict is the JSON `status` field —
  the process exit code is 0 either way. A cold first load (freshly written
  tree, AV scanning, cold CUDA init) legitimately takes several minutes before
  `neural_ready`; the host kills workers only on proof of death (heartbeat
  stop, exit, error status), never for slowness, so harness deadlines are
  generous by design. Worker stdout/stderr lands in
  `%TEMP%\voxtrix\link_<pid>_<ms>.process.log` unbuffered.
- `--resonance-test <result-json>`: acoustic-contract and voice-surface check.
  It round-trips schema v1/v3 identities in an isolated state root, rejects raw
  program bypass, and when `voxtrix-host.exe` is built runs an acoustic-only
  synthetic session (no Python worker, no microphone, no remote client).
  Screenshots beside the JSON are in-process `DrawToBitmap` evidence.

Phase-1 measurement harnesses (same result-JSON verdict conventions):

- `--voice-device-matrix <result-json>`: real-endpoint validation matrix. The
  host's `probe_devices` command opens a stream on every enumerable endpoint
  (each probe on its own thread with a 6 s deadline — broken drivers can hang
  inside stream creation and must never wedge the control plane) and records
  per-device opened/error truth. Diagnostic only: the host refuses while the
  engine runs. A machine-level microphone privacy denial surfaces as
  `privacy_note`; the first-run Windows consent gate can flip outcomes between
  runs, which the matrix is designed to expose rather than hide.
- `--voice-soak <result-json>`: long-run endurance. Holds a synthetic acoustic
  session for `FLUXFORM_VOICE_SOAK_MINUTES` (default 2 for harness validation;
  operators set hours for real endurance runs), sampling telemetry and host
  working-set every 5 s into the result JSON — memory growth, worst p99 and
  pump-activity continuity are evidence fields, not assertions.
- `--voice-model-bench <model-path-or-empty> <result-json>`: model health
  benchmark. The percentile scoring arithmetic is validated in-process on
  every run; the live conversion measurement only runs with a real `.pth`
  (synthetic source, neural conversion, 30 s inference sampling) and reports
  `skipped` honestly otherwise.
- `--voice-loopback <result-json>`: true wire-latency measurement. Endpoint
  names come from FLUXFORM_LOOPBACK_OUTPUT / FLUXFORM_LOOPBACK_INPUT (machine-
  local topology; absent = honest skip). The host `measure_loopback` command
  writes a 3 kHz click train to the output, records the input, and matches
  returning onsets against emission instants using cpal callback timestamps —
  shared QueryPerformanceCounter clock on WASAPI. Diagnostic-only, refused
  while the engine runs. Measured on the dev machine VB-Audio Cable A pair:
  median ~105 ms wire latency with sub-millisecond spread — far above what
  in-process estimates assume, which is exactly why the harness exists.
  Windows microphone consent is per executable PATH: the dev target binary
  can be denied while the identical dist copy is granted.

Native host rebuilds must be copied into the runtime tree before shell
validation sees them: `cp voxtrix/native/target/release/voxtrix-host.exe
dist/HEARTLINK/FLUXFORM/voxtrix/host/voxtrix-host.exe` — the shell prefers
`voxtrix/host/` over the cargo output path and a stale copy reports
`unknown command` for new protocol verbs.

- `--calibration-test <result-json>`: calibration wizard and offline A/B
  validation. Generates a deterministic speech-like fixture in-process,
  imports it through the host calibration engine, asserts the measured
  levels/candidate-count shape, validates the four loudness-matched preview
  WAVs, round-trips the minimal mastering chain through `set_acoustic`
  (apply path proof independent of whether the fixture earns a
  recommendation), verifies cancel hygiene, and renders the offline A/B
  rehearsal artifacts. The live-record path needs real hardware and is not
  harness-covered; the import path is engine-independent by design.

- `--voice-wizard-test <result-json>`: first-run voice setup wizard
  validation. Drives the five-step state machine in-process (welcome /
  devices / readiness / levels / finish), commits system-default device
  selections through the same path the UI uses, asserts completion-flag
  persistence in the XML preference store, validates the noise-floor and
  speech-level percentile arithmetic against exact answers, and captures
  per-step PNG evidence into `voice-wizard-shots/` beside the result JSON.
  The live measurement pass needs a real microphone producing real speech
  and is manual-test-only; the wizard never leaves the audio engine running
  (wizard-owned sessions are stopped and output-mute cleared on every exit
  path).

Voice cold-start measurements (P2-D, 2026-12): the worker emits timestamped
`[voxtrix-load +N.NNNs]` markers into the host-side process log at every load
phase boundary (additive observability in rvc_worker.py — zero behavior
change). Measured warm-cache breakdown on the development machine (deffy.pth,
CUDA): python startup ~7ms, torch import 2.1s, checkpoint validation 0.11s,
rvc-core module imports 6.5s (of which transformers/HuBERT chain ~3.2s,
rmvpe/scipy ~0.9s), synthesizer load 0.5s, first inference incl. lazy RMVPE
load + CUDA-graph capture 3.3s — total ~12.7s. The "minutes" first-start cost
is Defender scanning the torch/transformers DLL tree on a fresh install, which
is per-file and cannot be threaded away: measured threaded vs serial import of
torch+transformers differs by ~1% (imports are GIL-bound module execution, not
I/O). Structural conclusion: the per-session load cost is near-irreducible;
the only honest latency lever is paying it BEFORE the operator presses start
(anticipatory prewarm), which trades persistent GPU/memory occupation and
requires link-lifecycle surgery in defreal-audio + host. Do NOT attempt
import-time micro-optimization — measurement has ruled it out.

- `--voice-prewarm-test <model-path> <result-json>`: anticipatory prewarm
  validation. Drives the real product paths — surface-entry prewarm trigger,
  then synthetic conversion start — asserting the parked worker reaches
  ready, the session adopts the park (telemetry `prewarm.adopted` wire
  proof), the adopted session reaches neural ready, and the honesty flag
  clears at stop.

- `--voice-prepare-test <model-path> <result-json>`: voice runtime
  preparation validation. Drives the one-time preparation pass end-to-end —
  synthetic neural session through the full worker load, observer state
  machine to completion — asserting the worker reaches ready, the session is
  stopped afterwards with nothing left running, and the audit log carries
  both boundary events.

Anticipatory prewarm (P2-D stage 2): `prewarm` host command parks a started
NeuralLink ahead of session start — the link's worker load is asynchronous by
design, so parking is just starting early. `Host::prewarm` refuses during a
session, replaces mismatched/failed slots, no-ops on a healthy duplicate.
Adoption requires STRUCTURAL config equality (`structurally_matches` — paths,
rates, block geometry, seed; voice params are live state refreshed onto the
link at adoption, so a retune never forces a reload) and transfers ownership
into the pump through `AudioEngine::start_with_neural_link` / the SynthDriver
prewarmed parameter — the parked link is consumed by the first matching
start. Idle eviction at PREWARM_EVICT_SECS=600 drops the park (checked at
every command dispatch; telemetry polls make that timely). Wire honesty:
telemetry `prewarm.state/load_step/load_detail/parked_secs/error` while
parked, `prewarm.adopted` for the session that consumed the park, cleared at
stop. Shell: `MaybePrewarmVoice` fires at voice-surface entry when runtime +
model are complete (preference `voice_prewarm` default on, test-menu toggle,
re-arms when the park is consumed/evicted), and MUST call VoiceEnsureTimer —
telemetry polling is timer-driven, nothing else guarantees it. Validated by
`--voice-prewarm-test` (park ready, adoption wire-proof, adopted session
ready, honesty flag cleared).

Worker reaping backstop: the bridge reaps the python worker on every
controlled teardown, but an abruptly dying host never runs that path. The
worker now takes `--host-pid` and exits when the pid disappears (2 s poll,
PROCESS_QUERY_LIMITED_INFORMATION). ctypes handles are 64-bit — OpenProcess
needs explicit restype/argtypes or truncation misreads valid handles as zero
and kills the worker seconds after every spawn (measured failure shape:
restart loop, loads never completing, near-zero CPU). Dev-machine note:
repeatedly rebuilding voxtrix-host.exe resets Defender's binary reputation,
which can multiply torch import cost ~10x in the host-spawned context while
python-spawned imports stay fast — an environment artifact, not a regression;
the stable shipped binary does not exhibit it.

Voice runtime preparation (P2-D stage 1): `VoicePrepareRuntime` in
VoiceWorkspace.cs — a one-time-per-installation operator action (voice test
menu + wizard readiness step) that loads the model end-to-end on the
synthetic source, then stops. The worker exits; the AV scan cache and python
bytecode cache persist, converting future first starts from minutes to the
warm floor. It does NOT keep anything resident and does not hide the honest
per-session load — that is stage 2 (anticipatory prewarm), deliberately
separate deep work requiring link-lifecycle surgery in defreal-audio plus a
GPU/memory occupancy policy. Completion rides the existing telemetry refresh
cycle (`VoicePrepareRuntimeObserve`) — no new timers or threads; outcomes
are audit-logged as session boundary events.

Voice setup wizard (P2-C): `src/VoiceWizard.cs` — a five-step first-run
dialog (template: `FirstTransformationWizard` in Onboarding.cs). Offered
once when the operator first opens the Voice destination with no device
selections saved (deferred past navigation via BeginInvoke so the modal
never re-enters layout); replayable any time from the "Test my voice" menu.
Skippable; both completion and skip persist as `voice_setup_completed` /
`voice_setup_skipped` preferences. The device step commits through the same
fields Voice Studio uses (`voiceInputDevice`/`voiceOutputDevice`), the
readiness step surfaces the existing `VoiceNativeProblem()`/
`VoiceRuntimeProblem()` diagnostics rather than duplicating them, and the
levels step runs a wizard-owned muted synthetic-path measurement session —
two passes (silence then speech), median noise floor vs 80th-percentile
speech level, statistics pure-function validated. The wizard NEVER starts
conversion, never touches routing, and unmutes/stops its own session on
every exit path including cancel.

Protocol/unit validation:

```bash
PYTHONPATH=engine ./runtime/python.exe tests/verify_shm_protocol.py \
  --json tests/generated/verify-shm-protocol.json

./runtime/python.exe -B tests/verify_inference_stamp.py
```

`verify_inference_stamp.py` uses a synthetic tree to pin artifact-bound
inference-evidence behavior: schema v1 build-only stamps are invalid in
packaged trees, while development staging without package provenance keeps the
legacy lightweight behavior; executables, runtime/python.exe, direct engine
payloads or the packaged file manifest changing after validation must force a
fresh probe. It also pins the
release-builder invariant that inherited diagnostics are stripped before the
release diagnostics folder is recreated.

Lightweight deterministic GUI validation (no camera, engine, GPU or replay
fixtures; runs in seconds):

```bash
root=$(pwd -W)
./dist/HEARTLINK/FLUXFORM/FLUXFORM.exe --authoring-test   "$root/tests/generated/authoring-test.json"
```

`--authoring-test <result-json>` validates the refinement-authoring state
machine in-process: the atomic refinement master switch (both masters move as
one undoable edit), subsystem preset apply/detect/Custom degradation with
single-step undo, extended sculpting presets/manual entry up to the bounded 200% ceiling,
scalar fluxshadow/color-match presets, the COSMETRIX
saved-look library round trip in `settings/looks`, the floating notice overlay's
no-reflow/no-control-overlap Studio geometry, compact sheet Close controls inset
from the rounded corner with a caption that fits, split-comparison pairing,
compositing, live drag propagation, drag bounds, mirror behavior and
stale-reference rejection, interface-motion mode-completion behavior, the
voice-model library (MRU ordering/dedupe/cap, strict `voice_model_history`
preference round trip and legacy seeding, five-row picker geometry with the
non-committing gear accessory, and the guarded real `.pth` rename with
identity-reference migration), first-run model-setup Windows command-line
quoting (a probe execution must preserve spaces, a trailing-backslash install
root and the status path), and
FLUX//DIRECTOR cue
assignment/preference persistence/activation refusal behavior without a camera
or engine. Director coverage includes the collapsed-by-default cue rail's
layout reclamation, focus transfer, `director_cues_expanded` round trip and
cue activation while hidden. Voice tuning coverage includes the
Simple/Advanced detail split, bottom-reachability of the scroll surface
(content height must own every arranged row) and the collapsed-by-default
presence bar's compact row and expansion. `tests/verify_prismatix.py` pins the static
architectural invariants for the same surface (region preset rows, execution
switches, DERMATRIX placement in the Skin region, saved-look library,
Director cue routing and dead-code elimination); `tests/verify_spectrix.py`
covers the anatomy companion registry.

Identity state isolation: any `--` harness mode redirects identity state into a
temporary tree (`FLUXFORM_IDENTITY_STATE_ROOT` overrides it). The consumer
portable tree is never written by harnesses. `--visual-audit` takes its
developer fixtures from `FLUXFORM_FIXTURE_DIR`, e.g. `FLUXFORM_FIXTURE_DIR="$root/tests/generated"`.

FLUX//GENESIS portraits: source of truth is `src/Resources/genesis/`; `Build.ps1`
copies them to `assets/identities/genesis/`. `--authoring-test` covers seeding,
idempotence, deletion respect and restoration. Per-portrait face-source
qualification: `./runtime/python.exe -B tests/verify_heartlink.py --source … --rc3 … --avatar src/Resources/genesis/GENESIS-<NAME>.png --target tests/generated/art1.png`.

## Publication

```bash
py -3.12 -B packaging/stage_publication.py --dest artifacts/publication/FLUXFORM
py -3.12 -B packaging/stage_publication.py --verify artifacts/publication/FLUXFORM
```

The export is allowlist-driven: private dirs (`faces/`, `settings/`,
`diagnostics/`, `recovery/`, `audit-out/`, `RELEASE/`, `artifacts/`, `dist/`,
`FLUXFORM.LIVE/`), runtime trees (`runtime/`, `voxtrix/runtime-dev/`,
`voxtrix/native/target/`), checkpoints (`vendor/dot/saved_models/`,
`rvc_core/assets/*.bin|*.pt`) and `packaging/portable-build.config.json` can
never be staged. Machine-local paths in docs are rewritten to placeholders.
`vendor/**` and `voxtrix/**` carry `-text` in `.gitattributes` — hash-pinned
files must round-trip byte-exact.

DERMATRIX validation uses the deterministic renderer test plus the real-pipeline command-path proof:

```bash
./runtime/python.exe -B tests/verify_cosmetrix.py
./runtime/python.exe -B tests/verify_dermatrix_integration.py \
  --source vendor/dot/src/dot \
  --rc3 vendor/fluxrefine/rc3 \
  --avatar tests/generated/art0.png \
  --target tests/generated/art1.png
```

## SANCTUM additions

- `engine/dependencies.py` / `src/Dependencies.cs` are paired dependency manifests (Python authoritative for worker, C# for GUI) — keep pins in sync.
- Checkpoint-free core candidate: `py -3.12 packaging/build_portable.py --core` (id prefix `core-win64-`, class `PUBLIC_CORE_CANDIDATE`).
- Builder v4+ preflights audited DOT/RC3 source pins (`source_hashes.json`, `update_hashes.json`, restricted GPEN when non-core) against the machine-local input trees BEFORE copying — runtime staging re-verifies the same pins on every user launch, so a drifted input tree yields an artifact that fail-closes for everyone. If preflight fails, sync the diverging files byte-exact from the vendored repo copies (`vendor/dot/`, `vendor/fluxrefine/rc3/` are source of truth — watch LF/CRLF: `.bat` files in the vendored tree are LF, and a CRLF-converted input copy fails the pin). This exact failure cost a full build cycle in the v1.0.5 release (`run_omnitrix.bat`, 15 extra CR bytes).
- Pin sanitization ledger: `docs/sanctum/PURIFICATION_MIGRATION.json`; `packaging/sanitize_pins.py` is one-shot, do not re-run.
- `SOURCE_MANIFEST` constant lives in `engine/heartlink.py`, `engine/portable_runtime.py`, `tests/benchmark_parity.py` — migrate all three together.
- Golden Master `portable-win64-20261205T084431Z` is immutable: never modify, repackage, delete, or upload.
- `RELEASE/` in the project root is the owner's live installation. Update it from a validated candidate by replacing pure-content entries (`FLUXFORM.exe`, root docs, `engine/`, `vendor/`, `runtime/`, `repair/`, `assets/`, `voxtrix/` from the addon tree, `profiles/Neutral.json`) while NEVER touching user-controlled data: `settings/`, `identities/`, `faces/`, `recordings/`, `diagnostics/`, user profile JSONs, `voxtrix.backup-*`.

## FLUX//CONTINUUM restoration boundary

- `vendor/fluxrefine/rc3/source_hashes.json` covers the public DOT baseline plus the separately classified `gpen/retinaface/` implementation subtree.
- `vendor/fluxrefine/rc3/restricted_gpen_hashes.json` covers only GPEN restoration glue/model code (`align_faces.py`, `face_enhancement.py`, `face_model/`, and GPEN package glue). Do not treat all of `gpen/` as one rights artifact.
- Restricted-source verification is conditional on `face_enhancement.py` or `face_model/` being present; their absence in a public core is expected, not corruption.
- `GPEN_SOURCE_MANIFEST` also lives in `engine/heartlink.py`, `engine/portable_runtime.py`, and `tests/benchmark_parity.py`; migrate it together with `SOURCE_MANIFEST` and `UPDATE_MANIFEST`.
- Restoration-boundary regression: `PYTHONPATH=engine ./runtime/python.exe -B tests/verify_restoration_boundary.py --source vendor/dot/src/dot --rc3 vendor/fluxrefine/rc3`.
- Dependency mirror regression: `python tests/verify_dependency_sync.py`; rights schema regression: `python tests/verify_artifact_rights.py`.
- Public-core degradation regression: `python tests/verify_core_degradation.py --tree <portable-core-tree>`.
- Publication pinned integrity regression: `python tests/verify_publication_integrity.py artifacts/publication/FLUXFORM`.
- Core release validation intentionally skips inference-dependent steps and records them as skipped; do not use missing-checkpoint inference failures as evidence of a core regression.

## FLUX//CONTINUUM user-acquired restoration (2026-12-09, v1.0.5)

- The 12 restricted GPEN implementation files are now **pristine upstream bytes** (sensity-ai/dot, pinned commit `64cb9db61047b3e7566613960e94653581489c55`) in every tree — the historical FLUXFORM-patched fork is retired. `restricted_gpen_hashes.json` pins the upstream blob hashes.
- The FLUXTRIX extensions (CUDA graph, fp16, weight validation, lazy detector) live in the FLUXFORM-owned adaptation layer `vendor/fluxrefine/rc3/updates/src/dot/restoration/gpen_upstream.py`, applied at runtime by `provider.py:activate()` as subclasses/module bindings over the user-acquired classes. Never re-inline patches into the restricted files.
- `engine/first_run_setup.py` acquires the 12 source files + GPEN-BFR-256/RetinaFace-R50 weights on the user's behalf, all sha256-pinned; upstream weight URLs verified byte-identical (GPEN-BFR-256 `56ba6ed9…`, RetinaFace-R50 `6d1de9c2…`).
- Installer preservation: `vendor/dot/saved_models/` + the restricted gpen impl files survive upgrade/reinstall/uninstall (user-acquired, rmvpe precedent). `Acquisition.cs` `PreserveUserState`/`IsPreservedFile`/`IsFullyPreservedDirectory` must stay in sync with the restricted file layout.
- After editing any `rc3/updates/` file, regenerate `update_hashes.json` (walk updates tree minus `__pycache__`) and migrate the `UPDATE_MANIFEST` constant in `engine/heartlink.py` + `engine/portable_runtime.py` + `tests/benchmark_parity.py` together; `GPEN_SOURCE_MANIFEST` likewise when `restricted_gpen_hashes.json` changes.

## Restoration bakeoff evidence harness

- Fixture capture and backend benchmarking are isolated test tooling; production `engine/heartlink.py` must remain unmodified for capture. See `docs/sanctum/RESTORATION_BAKEOFF.md`.
- Capture uses `tests/verify_heartlink.py` with `FLUXFORM_RESTORATION_FIXTURE_DIR`; benchmark uses `./runtime/python.exe -B tests/benchmark_restoration.py`.
- Current adapters are only `gpen-legacy` and `none`; do not add successor adapters without rights/provenance review.

## LIBERATION II additions (2026-12-06)

- Inaugural publication repository: `artifacts/publication/FLUXFORM` (fresh history, branch `main`). The pre-inaugural tainted-history staging is preserved at `artifacts/publication/FLUXFORM-pre-inaugural-tainted-20261205` — do not resurrect it.
- `packaging/privacy_markers.py` is the single source of private-marker definitions; it assembles the owner account marker at runtime so tooling output never re-leaks it. `stage_publication.py` and `release_inventory.py` both consume it.
- The publication boundary also rejects: `identity-*.json` private-state files, images outside reviewed locations, unapproved media/model types, `voxtrix.backup-*`, and private markers in binaries. Run `--verify` on any tree before calling it publishable — it has caught real leaks in freshly written docs.
- Python validation must use the embedded `runtime/python.exe`; system `py -3.12` exists but lacks cv2/numpy. Tests needing GPEN-coupled modules use `tests/dot_test_shim.py` in the public core; genuinely GPEN-coupled pipeline sections SKIP by design there and must never be silently re-coupled.
- `tests/benchmark_parity.py` resolves DOT via `FLUXFORM_DOT_ROOT` or the vendored tree — never hardcode machine paths in tests (export rewriting turns them into non-functional placeholders).
- csc.exe output is not byte-deterministic (PE MVID); reproducible-build evidence is size + behavior, not hash equality. Current export builds: 8,201,728 bytes after the 2026-12 dead-tree removal; any source edit moves the size.
- VOXTRIX artifact identity is proven: `rmvpe.pt` is byte-identical to the upstream lj1995 mirror; `hubert_base/pytorch_model.bin` is a tensor-identical (213/213) transformers conversion of ContentVec `checkpoint_best_legacy_500.pt`. RMVPE is release-boundary `USER_ACQUIRED`: source/add-on payloads exclude the weight, while `voxtrix/worker/model_assets.py` and packaged `GET-VOXTRIX-MODELS.cmd` fetch the pinned upstream URL and verify bytes/SHA-256 before use.
- The sole bundled starter voice lives at `voxtrix/voices/deffy/{deffy.pth,deffy.index}` and is owner-attested for add-on redistribution. `packaging/build_voxtrix_addon.py` copies only that explicit allowlist into `voxtrix/voices/deffy/`; the GUI selects it only while `voice_model` is unset, and publication/source exports must continue to exclude the binary payload.
- Core candidate validation: `tests/validate_release.py --candidate <tree> --core --skip-voice` when the tree carries the voice payload but no authorized voice fixture. Core candidate `core-win64-20261206T235440Z` passed 10/10; it is NOT promoted — finalization requires explicit maintainer authorization.
- **v1.0.1 launch (2026-12-08)**: newer candidate `core-win64-20261208T012356Z` passed 11/11 applicable core steps + release gate and IS owner-authorized for public distribution as public preview, together with the VOXTRIX add-on (validation incomplete — owner accepted). Release: GitHub `v1.0.1` at `github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice` (multipart assets, unsigned). Owner decisions recorded in `docs/sanctum/OWNER_DECISIONS.md`; activation is a risk decision, NOT legal clearance — CUDA/cuDNN counsel review never performed. FLUXFORM.LIVE release manifest carries exact bytes/SHA-256 for both packages.
- GENESIS per-portrait real-pipeline qualification passed for all four portraits (2026-12-06); repeated "No face detected" lines in heartlink logs are expected occlusion-phase noise, not failures — verdict is the final JSON transcript plus absence of traceback.
- `FLUX-LIBERATION-II-REPORT.md` at the root is the consolidated release-readiness report and ships in the export.

## FLUX//NULLTRIX V additions (2026-12-07)

- Benchmark driver `tests/benchmark_nulltrix5.py`; variants `baseline`/`current`/`alias:base@spec_key=value` (e.g. `cur_ahead:current@overlap=ahead`). Frozen pre-V variant in `artifacts/nulltrix5/variants/baseline/`.
- **Only interleaved same-session A/B benchmark comparisons are valid on this machine** — background GPU load swings absolute fps up to 4x between sessions.
- Overlay line-ending trap: `option.py`/`fluxscope.py` are CRLF, `camera_utils.py` is LF; patch scripts must auto-detect. Never let `__pycache__` into `vendor/fluxrefine/rc3/updates/` — it corrupts the manifest.
- `DOT_FLUXCORE_OVERLAP=ahead` enables launch-ahead pipelining (worker spec `overlap`, `--overlap` CLI). `FLUXFORM_TEST_OVERLAP=ahead` enables it in verify_heartlink.
- mesofar-class profiles with `color_match != off` use the host GPEN route by design (`host_color_match` residency fallback), not a bug.
- SCH-02 GPEN launch-ahead: worker spec `gpen_ahead` (default `on` when overlap active) gates the speculative residency GPU front; validated exact within the intrinsic nondeterminism floor; +19.3%/+7.4% v2-over-v1 on ether/refinement at 1080p.
- `tests/verify_overlap_parity.py` is the exactness harness: replayed-packet serial/overlap/control comparison; strict byte equality is unachievable in this pipeline even serial-vs-serial (MediaPipe threading/CUDA atomics) — verdict is overlap-divergence <= control noise floor. rc=1 means "mismatch verdict", read the diff stats.
- Benchmark soaks require an exclusive machine — concurrent GPU work starves per-second telemetry rows and fails the active-row gate environmentally.
- Full report: `audits/NULLTRIX-V/REPORT.md`; state: `audits/NULLTRIX-V/CONTINUATION.md`.

## Bootstrap installer additions (2026-12-08)

- `packaging/installer/Acquisition.cs` is the single acquisition engine used by both installer families. Do not fork download/resume/hash/extraction/upgrade/uninstall logic into NSIS or WiX script.
- `AppDomain.CurrentDomain.BaseDirectory` ends in a backslash. GUI child-process command lines must use `Engine.Join` (or equivalent Windows argv escaping); naive `"` + path + `"` quoting corrupts trailing-backslash install roots.
- Build wrappers with `powershell.exe -NoProfile -ExecutionPolicy Bypass -File packaging\installer\Build-NSIS.ps1` and `packaging\installer\Build-WixBundle.ps1`. The scripts download pinned portable NSIS 3.13/WiX 3.14.1 tools into `dist/build-tools`; machine-wide installation is unnecessary.
- Generate release metadata with `packaging/build_acquisition_manifest.py`; see `packaging/INSTALLER.md` for exact release-upload ordering and hosting constraints.
- Validation: `./runtime/python.exe -B tests/verify_acquisition.py` plus `./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts` after building wrappers.
- BitTorrent is schema-reserved but intentionally not enabled: dependency target mismatch with the inbox .NET 4.0 toolchain, cache/privacy UX, and unresolved redistribution/provenance review must be settled first.

## Installer/torrent validation additions (2026-12-08)

- Installer regression commands:
  `./runtime/python.exe -B tests/verify_acquisition.py`
  `./runtime/python.exe -B tests/verify_torrent_sharing.py`
  `./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts`
- `tests/verify_torrent_sharing.py` is the authoritative deterministic torrent boundary test: metadata allowlist/determinism, web-seed hybrid install, quiet default-off behavior, manual loopback peer transfer with web seeds disabled, stop-file lifecycle, and uninstall cleanup.
- BitTorrent web-seed trap: MonoTorrent expands directory-style seeds as `<seed>/<torrent-name>/<file>` only for multi-file torrents; single-file torrents require exact file URLs. `build_acquisition_manifest.py` handles this deliberately.
- The custom WiX bundle uses `FluxformBootstrapper.cs` and requires the `wix.bootstrapper/host` section in `BootstrapperCore.config`; without it Burn fails before chain execution with `0x80070490`.

## Installer / INITIATRIX additions

- Acquisition/torrent validation: `./runtime/python.exe -B tests/verify_acquisition.py`, `./runtime/python.exe -B tests/verify_torrent_sharing.py`, `./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts`, and `./runtime/python.exe -B tests/verify_initiatrix.py`.
- INITIATRIX audit capture is real-window evidence, not a mockup: `FLUXFORM_INITIATRIX_AUDIT="$root/dist/initiatrix-audit" ./dist/installer/FLUXFORM-Bundle-1.0.1.exe`; set `FLUXFORM_INITIATRIX_NOANIM=1` for reduced-motion evidence.
- WiX v3 managed bootstrapper applications do not automatically honor `bal:Overridable`; `FluxformBootstrapper.cs` must parse `Command.GetCommandLineArgs()` for supported `Name=Value` variables. Git Bash can rewrite `/quiet`; use `MSYS2_ARG_CONV_EXCL='*'` or PowerShell for Burn command-line tests.
- `FluxformBootstrapper.cs` is UTF-8 with BOM and .NET Framework csc is encoding-sensitive. Do not let patch scripts turn C# `\n` escapes into literal newlines.

## Optional virtual-camera proof (2026-12-10)

### Virtual-camera installer component (2026-12-10)

- The camera ships as an optional acquisition component (`vcam`), **default-selected** per owner decision: disclosed opt-out, never hidden inclusion. Payload: `packaging/build_vcam_addon.py` → `FLUXFORM-VCam-Addon-Win64.zip` (~330 KiB) with layout `FLUXFORM/vcam/native/{FluxformVcamSource.dll,FluxformVcamCtl.exe}` (flat) + `Install-Vcam.ps1`/`Uninstall-Vcam.ps1`. Nothing in the payload is active; only the elevated install step registers the driver.
- Release assembly: pass `--vcam <zip-or-parts.json>` to `packaging/build_acquisition_manifest.py` beside `--core`/`--voice`; candidate-mode auto-detects `FLUXFORM-VCam-Addon-Win64.zip[.parts.json]`. `zip_facts` rejects vcam archives without `FLUXFORM/vcam/` entries.
- `Install-Vcam.ps1` resolves the flat shipped layout first and falls back to the deep MSBuild output layout in development trees.
- `Acquisition.cs` implements `--vcam-policy on|off` (mirrors `--voice-policy`) plus generic `--select/--skip vcam`; post-extraction `TryRegisterVcamDriver` runs the one-time elevated registration centrally for BOTH installer flows — failure never fails the visual install (Settings can rerun it). NSIS `SEC_VCAM` is a default-checked checkbox section passing `--select/--skip vcam`; the WiX bundle passes `--vcam-policy "[InstallVcam]"` on install and repair; the bootstrapper `vcamT` checkbox sits beside `voiceT`, default-checked, with manifest-driven exact sizes.
- **After editing Acquisition.cs, rebuild `dist/installer/FLUXFORM.Acquisition.exe` via `Build-Acquisition.ps1 -Destination dist/installer` — `tests/verify_acquisition.py` exercises the dist binary, and a stale engine cost a full diagnostic cycle.**
- Validation: `tests/verify_acquisition.py` covers the vcam component end-to-end (fixture zip with a benign `exit 0` stub installer, extraction byte-pinning, registration-firing log pin); `tests/verify_installer_packaging.py` pins the static surface of all five integration files.
- Not yet done: finish_candidate/build_portable release-orchestration invocation of `build_vcam_addon.py` (release-time wiring), WiX/NSIS compile verification (toolchain-gated), publication/stage_publication entries for the website downloads, signing decision for the COM DLL.

- Native proof build: `powershell.exe -ExecutionPolicy Bypass -File ./vcam/Build-Vcam.ps1`; outputs are under `vcam/native/*/x64/Release/`.
- Elevated proof registration helpers are `vcam/Install-Vcam.ps1` and `vcam/Uninstall-Vcam.ps1`. Do not run them silently as part of normal build/validation; they modify HKLM COM registration and `%ProgramData%`.
- Static invariant check: `python tests/verify_vcam.py`. It pins the 500 ms heartbeat watchdog, unique FLUXFORM CLSID, HKLM registration, attribution, CPU proof buffers, and the rule that `Build.ps1` never silently includes the optional driver in the portable base tree.
- `src/VirtualCamera.cs` is an environment-gated proof writer (`FLUXFORM_VCAM=1`, `FLUXFORM_VCAM_CTL=<installed FluxformVcamCtl.exe>`), not final product UX. It conservatively blacks split-reference frames because exact split composition is not yet shared with the sink.
- `docs/vcam/PHASE2-PROOF.md` records the transport byte contract, hardware validation checklist, and proof limitations. Do not claim exact clean-output parity until split/identity composition and receiver hardware evidence are complete.

## In-app update additions (2026-12-10)

- `src/Update.cs` implements release checking and launch handoff. The stable feed is `https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/latest/download/fluxform-acquisition-manifest.json`; `FLUXFORM_UPDATE_MANIFEST` is a development/test override. The check downloads only the small schema-v1 acquisition manifest, enforces HTTPS except loopback HTTP test feeds, enables TLS 1.2 explicitly for the .NET 4.0 target, compares semantic versions, and never downloads payloads automatically.
- UX contract: automatic check is default-on but can be disabled by the strict `update_check_auto` preference in Settings › About. Manual failures are reported; automatic failures stay non-intrusive. Update availability must remain visible in Settings rather than relying only on transient notices. Update installation is always explicit, discloses download and approximate temporary free-space requirements, resolves unsaved drafts before closing, and never bypasses UAC for machine-wide installs.
- Installed-layout handoff launches the protected `<install-root>\FLUXFORM.Acquisition.exe` directly with `runas`. Do not copy an elevated helper to a user-writable temp path. Portable handoff copies `<portable-root>\updater\FLUXFORM.Updater.exe` to a non-elevated temp directory, passes `--target-app-root`, uses `<portable-root>.update-work` as the resumable workspace, and skips machine registration/driver re-registration.
- `Build.ps1` now builds the acquisition engine and copies the interactive binary to `updater\FLUXFORM.Updater.exe` inside the application payload. Initial machine installs also place `FLUXFORM.Acquisition.exe` at the install root for future updates. The root helper cannot overwrite itself while performing an update, so acquisition-engine behavior changes in later releases may require a versioned-helper design; schema v1 must remain fail-closed.
- `packaging/installer/Acquisition.cs` owns update execution through `--target-app-root`, `--wait-for-exit-pid`, `--skip-registration`, and `--skip-driver-registration`. It remains the single download/resume/hash/extraction/upgrade engine; do not fork updater logic into `src/Update.cs`.
- Installed component selection comes from `<install-root>\install-state.json` (`voice`/`vcam` rows), with directory presence only as the portable/fallback path. This preserves optional components in lockstep and avoids re-downloading voice merely because user voice files were preserved.
- The acquisition manifest is hash-pinning metadata but is still unsigned; HTTPS plus the GitHub release host remains the authenticity boundary. Treat manifest signing/Authenticode as release hardening before broad distribution. Upload `fluxform-acquisition-manifest.json` to the release marked Latest or in-app clients will keep seeing the prior release.
- Validation: `tests/verify_acquisition.py` now includes portable target-root update mode and owner-process waiting; `--authoring-test` includes pure version/manifest accounting. `tests/verify_installer_packaging.py` should be updated deliberately if helper layout or installer registration flow changes.

## VOXTRIX add-on version gating (2026-12-23)

- `VoiceAddonProblem()` refuses the staged `dist/.../voxtrix/` payload unless `addon.json:compatible_portal_version` equals the app version (`Portal.cs` `Version`), with a hash-pinned predecessor exception only for the 2.0.0 descriptor on 2.0.1. **The add-on payload is serviced independently of Build.ps1** — the dist add-on stayed stamped 1.1.3 across the entire 2.0.x line and voice silently refused to start even though all 47 worker files were already byte-current. Build.ps1 now restamps `compatible_portal_version`/`addon_version` (and the addon.json entry in addon-manifest.json) to the version parsed from Portal.cs whenever a staged add-on exists.
- The descriptor is a metadata gate, not protocol truth: `addon.json:protocol_version` tracks the host↔voxtrix-host command protocol (`Voxtrix.cs` = 1), while `rvc_worker.py PROTOCOL_VERSION = 2` is the shared-memory wire version checked by strict equality between voxtrix-host and the worker — different fields, don't conflate.

## VOXTRIX P2-E input-conditioning rejection evidence (2026-12-10)

`voxtrix-lab dfbench` now carries the permanent feature-gated DeepFilterNet3/RNNoise oracle benchmark (`--features dfn`, measurement-only). On the existing real-speech fixture mixed with deterministic white/fan/typing noise, standard streaming DeepFilterNet3 via `deep-filter-rt` 0.2.0 was **rejected**: corpus-median quality delta at nearest noise reduction was -10.12 dB SI-SDR / -0.28 dB consonant-LSD improvement, while CPU cost was 1.18-1.31 ms mean and 2.44-2.74 ms p95 per 10 ms frame versus RNNoise 84 us mean / 143 us p95. Algorithmic delay is 30 ms. The dependency is permissively licensed upstream, but the measured CPU/quality/dependency cost does not justify integration. Details: `docs/voxtrix/INPUT-CONDITIONING.md` P2-E addendum and `tests/generated/dfbench-report.json`. Do not re-litigate without a materially faster streaming runtime or broader real-world quality evidence.

## VOXTRIX real-model inference measurement (2026-12-10)

`--voice-model-bench` now carries failure-stage telemetry snapshots/null-safe reporting. First real `deffy.pth` measurement (development override root because the matching 1.1.0 candidate add-on intentionally lacks `assets/rmvpe/rmvpe.pt`; RTX 4060 Ti CUDA tree, synthetic validation input, 130 ms blocks, 13 telemetry samples over 30 s): inference mean **43.61 ms/block**, p95 **64.41 ms/block**, max **64.41 ms/block**, reported voice latency **432.92 ms**. Result file: `tests/generated/voice-model-bench-deffy-devroot.json`. This is a first point-in-time percentile measurement, not an endurance result.

## VOXTRIX audit-log rotation stress (2026-12-10)

`--voice-audit-stress <result.json>` now stress-proves privacy-audit retention and byte-cap behavior in a disposable tree. Measured result `tests/generated/voice-audit-stress.json`: 45 seeded session files pruned to exactly **40**, **18,724** cap-probe writes accepted before exhaustion, newest file **4,194,379 bytes** vs cap **4,194,304** plus final marker allowance, **18,727/18,727** lines parsed with zero bad lines, `log_cap_reached` present, post-cap writes exhausted. Status **passed**. The harness was first validated from a temporary build. The originally planned 120-minute acoustic-only soak was deliberately stopped as low-value: the current soak harness uses `acousticOnly=true`, so it does not exercise the neural worker/model path that dominates endurance risk.

## v1.1.0 release closeout evidence (2026-12-10)

- The draft candidate's `rc3-manifest` failure was input-tree drift, not artifact bitrot: `C:/myProjects/FLUXREFINE/phase1/rc3/source_hashes.json` and `update_hashes.json` were rewritten after that draft had been copied/validated. `packaging/build_portable.py` now fail-fast verifies the three RC3 manifest files themselves against the audited constants in `engine/portable_runtime.py` before copying, so this class of bad candidate cannot consume another full build cycle. The same script also restores its own sibling directory to `sys.path` so `py -I` isolated invocation can import `build_voxtrix_addon`.
- RMVPE remains deliberately absent from source and VOXTRIX add-on payloads. The exact pinned acquisition path was validated from the packaged payload layout: `worker/model_assets.py --download-rmvpe` produced 181,184,272 bytes with SHA-256 `6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193`. Combined packaged validation must explicitly perform this user-acquisition step after clean extraction before `voice_chain_validation.py`; otherwise the probe correctly refuses the neural path as incomplete.
- Fresh v1.1.0 candidate under closeout: `artifacts/candidates/core-win64-20261210T192752Z`. Base public-core validation passed 11/11 steps in 299.6 s. Do not reuse the superseded draft `core-win64-20261210T171028Z` or any of its hashes.

## v1.1.1 release closeout evidence (2026-12-11)

- Hotfix candidate: `artifacts/candidates/core-win64-20261211T002323Z`, status `validated` (release gate passed 2026-12-11T02:13:34Z). It carries the VOXTRIX Program Files numba-cache fix; the packaged `voxtrix/worker/rvc_worker.py` SHA-256 is `8545c38ef6205e2794996f4337a5d31ee405a6e6f4c52124f2e93dea304fd88c` both in the addon tree and inside the addon zip. Any artifact whose worker hashes to `a53d2951e492b3af9db5e10bd33ca41b474b8d55fff926fbd722ec4f6a17e35a` (v1.1.0) is unfixed.
- Validation: base public-core matrix passed 11/11 in 236 s; combined clean-extraction base+voice matrix passed 12/12 in 584 s (`voice_packaged` 439 s: no-index 449, missing-index 447, valid-index 448 converted blocks in 60 s each, failure-recovery fail-closed and recovered). The pinned RMVPE user-acquisition step was repeated in the extracted tree before voice validation (181,184,272 bytes, SHA-256 `6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193`).
- `spectrix_audit` flaked once (`paint stress target active`, a 190 ms animation-deadline check) when a 6.6 GB acquisition-manifest rehash ran concurrently; it passed in the base run, twice standalone against the same extracted tree, and in the quiet rerun. Do not run heavy IO/CPU jobs concurrently with validation — the load-sensitive retry list does not cover spectrix.
- `packaging/finish_candidate.py` dropped `distribution_class`/`checkpoint_free` from candidate.json, which makes the release gate demand full-inference evidence and refuse checkpoint-free candidates; it now copies them from `engine/portable-build.json`. The v1.1.1 candidate.json was repaired with the same values build_portable would have written.
- Installer/static evidence: `verify_installer_packaging.py --require-artifacts`, `verify_acquisition.py`, `verify_torrent_sharing.py` all pass. The `dist/installer/manifest-test/` fixture was stale from the superseded v1.1.0 draft (it passed v1.1.0 incidentally because only the version is compared); it now holds the real v1.1.1 manifest.
- v1.1.0 remains validated evidence but must not be published or distributed: its voice addon contains the unfixed worker.

## v1.1.1 publication evidence (2026-12-11)

- GitHub release `v1.1.1` published (not draft, marked Latest) at `Defients/FLUXFORM-Live-Deepfake-Cam-Voice` with 14 assets — everything in the upload plan EXCEPT the two full zips: `FLUXFORM-Portable-Win64.zip` (2.44 GiB) and `FLUXFORM-VOXTRIX-Addon-Win64.zip` (3.69 GiB) exceed GitHub's 2 GiB per-asset ceiling and cannot be uploaded; the multipart parts are the distribution form. The v1.1.0 owner practice was identical even though the generated upload plan lists the full zips. Release was created as a draft, fully uploaded, size-verified, then published atomically so in-app updaters never saw a partial asset set.
- In-app update feed verified end-to-end: `releases/latest/download/fluxform-acquisition-manifest.json` serves bytes hashing to `07abf62d28a7939f312a656c773f48dcf70617f17d2cc96c93fd09b53f4467e5` (the v1.1.1 manifest); range requests on release parts return HTTP 206.
- Owner uploads confirmed live and byte-exact by re-download: `https://deffy.me/downloads/FLUXFORM-Setup-1.1.1.exe` (1,313,065 bytes, SHA-256 `27e43f66…d217`) and `FLUXFORM-Bundle-1.1.1.exe` (4,156,638 bytes, `f4a67162…f6d3`).
- `FLUXFORM.LIVE/src/config/release.ts` updated to v1.1.1 (installers, multipart GitHub packages, Google Drive complete-bundle mirror URL owner-supplied). `scripts/validation/browser.mjs` pins the expected installer hrefs per release — update them alongside `release.ts` or the browser suite fails on the previous version's URLs. The base package description's compressed/extracted figures were the voxtrix numbers verbatim since v1.1.0; corrected to the real base figures (2.62 GB / 4.73 GB).
- Website evidence: typecheck, lint, `validate.mjs` + `release.mjs`, production build and prerender, and the Playwright browser suite (7 viewports) all pass with the v1.1.1 metadata. The deployable tree is `FLUXFORM.LIVE/dist/`; production upload to Neocities remains an owner-only action per `FLUXFORM.LIVE/docs/DEPLOYMENT.md`.

## VOXTRIX Program Files numba cache fix (2026-12-10)

- Fresh machine-wide installs could sit forever at voice-load step 5/6: librosa's `cache=True` numba functions attempt to write beside `site-packages` under protected `Program Files`, and CPython `tempfile` can retry `PermissionError` indefinitely when Windows `os.access(..., W_OK)` overreports writability. The worker heartbeat honestly stays alive because the interpreter is spinning, so the supervisor does not kill it.
- `voxtrix/worker/rvc_worker.py` must establish `NUMBA_CACHE_DIR` before any librosa/numba import. The supported override is `FLUXFORM_NUMBA_CACHE_DIR`; the default is the per-user `%LOCALAPPDATA%\FLUXFORM\voxtrix\numba-cache` with a temp fallback. Probe writability by exclusive file creation, never by `os.access` or `tempfile` behavior. Do not move this cache into shared mutable application state: numba cache artifacts influence generated-code loading and must not become a cross-user writable code-integrity surface.
- Production reproduction evidence: the unpatched `C:\Program Files\FLUXFORM` worker spun in `tempfile._mkstemp_inner` beneath `numba/core/caching.py` before RMVPE printed its load message. With the relocated cache, the same production 250 ms/4 s geometry completed prewarm successfully (cold run: first inference completed after a ~15 s one-time numba/RMVPE pitch compile). `tests/voxtrix_host_check.py` carries the worker-cache relocation probe plus the full synthetic neural protocol regression.

## v1.1.2 in-progress hardening (2026-12-11)

- Privacy-cut session reset: `Stop()` still ends the session-scoped cut, but it now routes through `ResetPrivacyCutForVisualSessionStop()`, which pushes the cleared effective mute back into the native voice host and writes a `privacy_cut_reset` audit row (`cause=visual_session_stop`). Never reset `privacyCut` without reconciling host-side `output_mute`; `--resonance-test` proves silence at cut and restored synthetic output after reset.
- Virtual-camera lifecycle: disabling the Settings toggle now disposes `VirtualCameraOutputSink` rather than merely detaching it, so receivers see black and the session camera is removed. Hidden clean-output hosts are disposed once no window and no byte-oriented sinks remain; enabling the toggle can create the hidden host through `OpenOutput(false)`. Device-host creation retries at a low cadence after early failure, because installing the driver while FLUXFORM is already live is an expected path. Device activation runs on a dedicated persistent host thread so a slow/hung Frame Server activation cannot block transport frames; the successful host thread remains alive until sink disposal. `VirtualCameraHost` must keep COM/MF initialization balanced across retries and native activation exceptions.
- Virtual-camera queue: black events are protection events and clear/overtake ordinary queued frames. Ordinary frames are bounded by count and payload bytes, dropping oldest-first while preserving black/veil control ordering. Clean-output video delay similarly exposes `DelayQueuedFrames`, `DelayQueuedBytes` and `DelayDroppedFrames`; the Voice diagnostics surface shows the truthful queue/drop count while a delay is configured.
- Render Studio/CHRONOTRIX remains a development or explicit optional-runtime surface. `RenderStudioAvailable` gates the destination, command palette and Ctrl+4 on the presence of `chronotrix/worker.py` (including `FLUXFORM_CHRONOTRIX_ROOT`). `build_portable.clean_inherited_app_payload` strips inherited `chronotrix/`, and release inventory counts any shipped payload as a hygiene failure until the dependency/distribution decision is explicitly revisited.
- Combined Render Studio chain: workflow value `restyle-transform` (UI "Transform + Hyper-Realistic") deliberately runs Restyle first and the verified visual Transform last. Do not reverse the order without an owner decision: reversing it lets the generative pass repaint the swapped face and can drift the authorized identity. The Transform child starts lazily at the first restyled output so diffusion gets maximum GPU headroom; Wan idle CUDA cache is released before yielded frames enter Transform. Chained units carry normal per-frame subject decisions; frames that fail verification are restyle-only, not original-source frames, so operator copy must never call them "unchanged". Resume uses the small `restyle-last.frame` checkpoint as best-effort temporal-reference state, not as a correctness requirement. Never scan the durable final cache back into Restyle in chain mode: those frames are post-Transform, and cloud backends would upload the swapped identity as a generated reference. Cloud chained resumes therefore lack multi-frame generated first-frame anchors until a pre-transform ring checkpoint exists. `tests/verify_chronotrix_restyle.py` carries the fake-backend chain-order, subject, workflow-order, chunk-count, checkpoint and pause/resume proof.
- Hyper-Realistic reference resolution is deliberately centralized in worker job creation but mirrored in the Render Studio presentation: content-matched `<video-stem>-first-frame` image sidecar, then user `settings/restyle-realism-reference` (plus the documented alternate stems), then `generate_anchor` mode — the normal default. Never auto-use the raw CG source frame as a first-frame anchor; it anchors the appearance being removed. `manual` references pass `--restyle-reference`, automatic/default kinds pass no reference argument so the worker resolves them immutably, and `cleared` passes `--restyle-no-reference` (which also suppresses generation). In generate mode the local Wan backend renders a short high-step bootstrap clip once per job before chunking and frame zero becomes the static realism reference (`restyle-anchor.png` + `restyle-anchor.json` in the job dir, mirrored best-effort and never overwriting to the `<video-stem>-first-frame.png` sidecar for reuse by future jobs). Generation failure falls back to user-default/AEON with `anchor_generation_failed` evidence rather than killing the job; the cloud backend skips the bootstrap (no extra paid operation) and seeds the sidecar from its first output frame instead. Local Wan explicit realism references and temporal prior-output references are additive VACE conditioning inputs, not alternatives. For non-chain cloud chunks, the configured reference may anchor only frame zero; subsequent chunks use the generated frame at their first context-frame index, reseeded from cache on resume. `tests/verify_chronotrix_restyle.py` carries the discovery/disable, generation runtime/resume, additive-reference, generated-anchor and resume-seeding proofs.
- CHRONOTRIX runtime migration now has multiple predecessor fingerprints (`STANDARD_PREDECESSORS`). When worker/media/restyle implementation hashes change, append the immediately preceding exact runtime fingerprint instead of replacing older ones; otherwise queued or paused user jobs become artificially non-resumable. Transform/subjects hash changes still require a new job because their decision semantics are part of the checkpoint contract.
- Release metadata consistency is now pinned in `tests/verify_release_hygiene.py`: README installer links/badge/status, BUILDING's portable-version note, NSIS fallback version/manifest URL, and bootstrapper fallback copy must not drift from `src/Assembly.cs`. Update all of them in the same commit as any version bump.
- Upload-plan generation (`tests/generated/gen_upload_plan.py`) must classify destinations honestly: `github_assets` contains only files below the 2 GiB GitHub release-asset limit, oversized full archives are named under `github_oversize_excluded` with multipart parts as their distribution form, and complete bundles are mirror-only. Never instruct the owner to upload a >2 GiB full zip as a GitHub asset.
- Pre-start voice protection is pinned by `--resonance-test`: both the persisted output mute and privacy cut must already be present in the native chain before `StartAudio`, and clearing each owner must restore synthetic output. Never reorder `VoicePushChain()` after audio start.
- Known vcam diagnostics follow-up: `%ProgramData%\FLUXFORM\vcam\diag.log` can be admin-owned/read-only after elevated install or repair, so the managed sink diagnostics silently vanish for the unprivileged session. Prefer per-user diagnostics or a deliberate installer repair migration; do not weaken transport-file ACLs merely to make logging writable.

## CHRONOTRIX PGTFormer isolated benchmark (2026-12-11)

- PGTFormer exists only as an owner-approved isolated non-commercial benchmark under `artifacts/chronotrix/pgtformer-benchmark/`; never copy it into `dist/`, release payloads, `chronotrix/worker.py`, Transform, or production runtime acquisition. Production, redistribution, commercial use, public-core use, and public quality claims remain blocked by implementation/weights/VFHQ lineage even apart from quality.
- The separate overlay interpreter is `artifacts/chronotrix/pgtformer-benchmark/overlay/venv/Scripts/python.exe` (system Python 3.8.10, torch 2.0.1+cu118). Do not mutate the pinned production `runtime/python.exe` or the PyAV media-worker deps for it. Exact package pins live in `chronotrix/pgtformer-py38-dependency-lock.json`; install evidence is `overlay/installation.json`.
- Smoke evidence is `artifacts/chronotrix/pgtformer-benchmark/evidence/pgtformer-smoke.json`: 961/961 exact state-dict keys, local-files-only execution, bit-exact repeat, median about 1.164 s per 512 px three-frame window, peak about 2,451 MiB allocated / 3,736 MiB reserved. Upstream quirks: `PGTFormer.train()` does not return `self` (do not chain `.eval()`), and batching multiple independent three-frame windows fails TDResnetBlock shape broadcasting.
- Matched synthetic benchmark command: `voxtrix/runtime-dev/Scripts/python.exe -B tests/benchmark_pgtformer_matched.py` from the workspace root. Canonical evidence: `artifacts/chronotrix/pgtformer-benchmark/evidence/matched-clips/run-20261211T213716Z/pgtformer-matched-benchmark.json`, SHA-256 `870c09b2ad548decc8121e84d6a0a812076fc12f8b5b58ba224178853165b61d`. It uses oracle synthetic face crops, not detection/tracking qualification. Result: exports/timing/boundary/cut-reset mechanics passed, but reference fidelity did not improve in any of the six cases and materially worsened in five, ArcFace-proxy means fell in five of six, low-light error was not corrected, and throughput was only about 0.94-1.24 crop-frames/s. This does not support adoption.

## HEARTLINK virtual-camera staging (2026-12-11)

- The HEARTLINK portable tree (`dist/HEARTLINK/FLUXFORM`) carries the optional camera add-on as `vcam/` (`native/FluxformVcamSource.dll`, `native/FluxformVcamCtl.exe`, `Install-Vcam.ps1`, `Uninstall-Vcam.ps1`). It is staged, not registered: the HKLM driver install still requires the elevated Settings step ("Install camera driver (one-time, elevated)") or running `vcam/Install-Vcam.ps1` by hand.
- Restage after any change to `vcam/` or the native builds: `python packaging/build_vcam_addon.py --dest artifacts/vcam-addon/FLUXFORM-VCam-Addon-Win64.zip --manifest artifacts/vcam-addon/vcam-addon.json`, then extract the zip into `dist/HEARTLINK` (its entries already begin with `FLUXFORM/vcam/`). Do not copy `Install-Vcam.ps1` from the older `artifacts/manifest-smoke` zip: it predates the flat-layout lookup.
- Camera black-screen root cause (2026-12-11): `%ProgramData%\FLUXFORM\vcam\transport.bin` left by an elevated run is owned by Administrators with read-only rights for Users, so the non-elevated session's `Open()` throws "Access denied" and every frame is dropped silently. `Install-Vcam.ps1` now removes the stale transport file while Frame Server is stopped; the sink surfaces open failures through `Failure` (Settings status) and retries every 2 s. Never widen Users rights on this file: a writable transport lets local users inject camera frames.
- Clean-output reopen (2026-12-11): with the camera enabled the sink keeps the host alive after the window closes, so `CleanOutputHost` keeps a hidden STA `anchor` form and `Show()` marshals through `PostSta` (anchor), not `InvokeSta` (window, which silently drops work once the window is disposed). An operator close (not `CloseWindow`) clears the remembered window size, so the next open uses the default 960x540.

## v1.1.2 release closeout evidence (2026-12-19)

- Candidate: `artifacts/candidates/core-win64-20261219T094411Z`, status `validated` (release gate passed 2026-12-19). Version bumped 1.1.1 → 1.1.2 across `src/Assembly.cs`, `src/Portal.cs`, `README.txt`, `README.md`, `BUILDING.md`, `packaging/installer/FLUXFORM.nsi`; `verify_release_hygiene.py` passes.
- **RC3 input drift:** `C:/myProjects/FLUXREFINE/phase1/rc3` carries unaudited edits (`update_hashes.json`, `updates/src/dot/simswap/util/{liptrix,philtrix}.py`) and fails the builder's source-pin preflight. The build was run with `--rc3 vendor/fluxrefine/rc3` (the vendored audited copy, pin-matching); the machine config and the external tree were left untouched. If those edits are intended to ship, regenerate `update_hashes.json` and migrate `UPDATE_MANIFEST` in `engine/heartlink.py` + `engine/portable_runtime.py` + `tests/benchmark_parity.py` together.
- `--core` disables voice inputs by design (`build_portable.py` clears them); the VOXTRIX add-on was staged separately via `build_voxtrix_addon.py` into `VOXTRIX-Addon/FLUXFORM` and `candidate.json` was patched with `voice_addon` + `distribution.voice_addon` using the same library functions.
- Validation: base public-core matrix passed 11/11 in 204 s; combined clean-extraction base+voice matrix passed 12/12 in 709 s (`voice_packaged` 523 s: no-index 443, missing-index 444, valid-index 445 converted blocks in 60 s each, failure-recovery fail-closed and recovered). The pinned RMVPE user-acquisition step was repeated in the extracted tree (181,184,272 bytes, SHA-256 `6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193`). The extracted combined tree is preserved at `artifacts/validation-combined-core-win64-20261219T094411Z`.
- Payload hashes: base zip `bad78bb57854ba812f5166a2876571d1e9249de6d8af5ad5e676ab619c8890ac` (2,621,205,069 B); voice zip `467173647433b4ee10981c655b937053c2371ff47787de5e10bda7ea8d936a0f` (3,971,220,946 B); complete bundle `945d91aa2a693460392694b50638b90c4e60b6b180015846144f9e1eb1605621` (6,592,770,366 B). Packaged `rvc_worker.py` SHA-256 remains `8545c38ef6205e2794996f4337a5d31ee405a6e6f4c52124f2e93dea304fd88c` (v1.1.1 numba-cache fix still present).
- Installer/static evidence: `verify_acquisition.py`, `verify_torrent_sharing.py`, `verify_installer_packaging.py --require-artifacts`, `verify_initiatrix.py`, `verify_release_hygiene.py` all pass; `--authoring-test` on the candidate exe passed 77 cases. `dist/installer/manifest-test/` and `dist/installer/fluxform-acquisition-manifest.json[.sha256.txt]` now hold the real v1.1.2 manifest. Installers: `FLUXFORM-Setup-1.1.2.exe` (1,313,072 B), `FLUXFORM-Bundle-1.1.2.exe` (4,156,628 B), copied into the candidate dir.
- Publication follows the v1.1.1 pattern: the two full zips exceed GitHub's 2 GiB asset ceiling — the multipart parts are the distribution form; complete bundle is mirror-only. `upload-plan-v1.1.2.json` / `UPLOAD-PLAN-v1.1.2.md` classify destinations; `FLUXFORM.LIVE` release.ts + browser.mjs hrefs and the owner-supplied Drive mirror URL still need updating before the website ships 1.1.2.

## v1.1.3 release closeout evidence (2026-12-20)

- Candidate: `artifacts/candidates/core-win64-20261220T193841Z`, status `validated` (release gate passed 2026-12-20T20:30:52Z). Version bumped 1.1.2 → 1.1.3 across `src/Assembly.cs`, `src/Portal.cs`, `packaging/installer/FLUXFORM.nsi`, `README.md`, `README.txt`, `BUILDING.md`, `packaging/INSTALLER.md`; `verify_release_hygiene.py` passes. Source delta since 1.1.2 is ~28 C# UI files (Prismatix/SYMMETRIX/Studio/Voice/Settings/Onboarding polish), `Build.ps1`, `tests/verify_prismatix.py`; `engine/`, `chronotrix/`, `voxtrix/`, `vcam/` unchanged.
- Base build: `build_portable.py --core --rc3 vendor/fluxrefine/rc3` (external `C:/myProjects/FLUXREFINE` still carries unaudited drift; vendored copy used again). The build died once on a stray zero-byte `NUL` file in `dist/HEARTLINK/FLUXFORM` — remove with `python -c "os.remove(r'\\?\C:\...\NUL')"`, never copytree it.
- Voice add-on was restamped (voxtrix payload bytes unchanged; only `voxtrix/addon.json` version fields 1.1.2→1.1.3 + manifest row rehashed) because `voxtrix/runtime-dev` and the native host build were absent in this workspace. When staging from a validated candidate tree, prune validation residue first: the 1.1.2 tree carried `rmvpe.pt` + ~2.5k pyc files downloaded/generated during its combined validation; the bundle's residue gate caught rmvpe.pt and the tree was pruned to the manifest set before re-zip. `compatible_portal_version` is strict-equality — every version bump must restamp or rebuild the add-on, and remember the dev install's `voxtrix/addon.json` too.
- The base portable zip and complete bundle already carry the vcam payload (all 4 files); do not add `--vcam` to `build_complete_bundle.py` — its duplicate-entry guard rejects it (reverted attempt, 2026-12-20).
- `FLUXFORM-Assemble.cmd` is versioned: it embeds the expected zip SHA-256s; copying the prior release's file verbatim ships a broken integrity check. Regenerate by substituting version, build id, and the two expected hashes.
- Validation: base public-core 11/11 in 130 s; combined clean-extraction base+voice 12/12 in 594 s against the final voice zip (re-run after the restamp; voice_packaged 429 s). `--authoring-test` on the candidate exe passed 95 cases. `verify_vcam`, `verify_prismatix` (159 checks), `verify_acquisition`, `verify_torrent_sharing`, `verify_initiatrix`, `verify_installer_packaging --require-artifacts`, `verify_release_hygiene` all pass. RMVPE user-acquisition verified in the extracted tree (181,184,272 B, SHA-256 `6d62215f…`).
- Payload hashes: base zip `b74ca289f929df52472ebc85855b0cd12a929fd79680824a649c69c16f5b4b89` (2,621,291,628 B); voice zip `3ba2d3369437346d7188620f8bd286af429ea7cc04f904a41066482a2064fb99` (3,971,231,581 B); vcam zip same 318,228-B payload as 1.1.2; complete bundle `7b0ce104e03a29566f1028d281938224b235ab1d1cb8cfdf478c4a66ed52d162` (6,592,869,330 B). Installers: `FLUXFORM-Setup-1.1.3.exe` (1,313,071 B), `FLUXFORM-Bundle-1.1.3.exe` (4,156,638 B) in the candidate dir; `dist/installer/` manifest + manifest-test hold the real v1.1.3 manifest.
- Upload plan: `upload-plan-v1.1.3.json` / `UPLOAD-PLAN-v1.1.3.md` (18 assets; the two full zips exceed GitHub's 2 GiB ceiling — parts only; complete bundle mirror-only). Not yet published: GitHub release, `fluxform-acquisition-manifest.json` at the release tag, `FLUXFORM.LIVE` release.ts/browser.mjs, owner Drive mirror.
- **Post-release VoxtrixHost fix (2026-12-20, rebuild of the candidate core)**: `VoxtrixHost.IsRunning` raced `Process.HasExited` against an unstarted/disposed `Process` (`InvalidOperationException: No process is associated with this object`, crashing Voice-tab navigation). It now snapshots `child` and treats those states as not running. The candidate core was rebuilt in place (same build id): `FLUXFORM.exe` replaced, `engine/file-manifest.json` entry rehashed, residue pruned (3,084 post-run extras removed), base zip re-emitted (`7145aca7c659fb1bf95a308580fe5ed8d54eb49d38d991a36642a6f938e24091`, 2,645,853,401 B, parts re-split), acquisition manifest + complete bundle (`1d629e6c…`, 6,642,938,718 B) + SHA256SUMS + upload plan + `FLUXFORM-Assemble.cmd` (`COREEXPECTED`) regenerated. Voice zip unchanged.
- Authoring-test fragility uncovered by the fix: `ValidateDirectorCueRailLayout` asserted host-loss from live ambient `voxtrix` state. Once the dev `addon.json` became version-compatible, the Voice-tab `finally` navigation started a real persistent host, flipping the assert. The assert now installs an unstarted `VoxtrixHost` under `voiceHostLock` for its window. `--authoring-test` 95/95 on the candidate exe.
- Validation after rebuild: base public-core 11/11 (65 s, fresh tree). Combined clean-extraction base+voice 12/12 in 529 s — run with `--core` (a full-inference invocation on a checkpoint-free tree fails correctly, do not do that). `spectrix_audit` "paint stress target active" is timing-sensitive: it failed while extraction ran concurrently and passed on a quiet re-run — never run extraction alongside validation. Release gate re-run: VALIDATED.

## v2.0.1 release closeout evidence (2026-12-22)

- Candidate: `core-win64-20261222T000809Z` (cycle-2; cycle-1 `core-win64-20261222T000332Z` was superseded before publication). Publication commit `33291c2b` tagged `v2.0.1`, pushed to `Defients/FLUXFORM-Live-Deepfake-Cam-Voice` main. Full qualification matrix, security audit and rollback procedure: `C:/workspace/release-pipeline/RELEASE-DOSSIER-v2.0.1.md`.
- Validation on the final candidate: core public-core 11/11 in 147 s (first pass); combined clean-extraction base+voice 12/12 in 745 s with `voice_packaged` rc=0; `--authoring-test` passed 140 cases; `verify_prismatix` 173/173; `verify_acquisition` 12/12; `verify_torrent_sharing` 5/5; `verify_installer_packaging --require-artifacts`, `verify_release_hygiene`, `verify_vcam` all pass. Release gate: VALIDATED.
- Three real fixes landed in the v2.0.1 delta during cycle-2 qualification: (1) seven stock `MessageBox` sites in the Components/acquisition UI converted to the documented FluxDialog idiom (prismatix static-conformance regression); (2) `--authoring-test` palette-lifetime assert changed from a fixed 500 ms clock window to a bounded quiescence-wait — v2.0.0 failed identically on this machine, exonerating the delta; fades complete at quiescence, the fixed window was the artifact; (3) `verify_torrent_sharing.py` now clears stale LOCALAPPDATA seeder state (`stop.request`) before launch — cross-run contamination, production always deleted stale stop-requests correctly.
- M4 performance closure: selective VOXTRIX repair parallelized the catalog scan (~90 s -> ~15 s; one-file repair >8 min -> ~15 s) with hash verification unchanged. Removal remains inherently serial per-file filesystem work (journal-existence scan 28.5 s + moves 159.8 s for ~25k files) — correct by construction, user voices preserved, already 2-3x faster than the v2.0.0 extraction path. Alpha2 timing CLOSED as environmental with quantified evidence: 9.5 fps production vs the 19.6 fps passing reference, mean wire-accepted frame age 175 ms on a workstation at sustained 37-62% desktop GPU load; compositor source byte-identical to shipped v2.0.0.
- Candidate-tree hygiene: validation trees regenerate `__pycache__` and privacy-sensitive voice-audit logs AFTER their zip is written. The rebuild pipeline now scrubs every tree to the authoritative zip content set (zip-convention verification is the drift gate) — 3,052 residue files were removed from the cycle-1 tree. Never hardlink-release zips into a tree that later gets validation-run in place.
- Publication: GitHub release `v2.0.1` published (not draft, marked latest) with 12 assets — both installers, base parts 001-002 + parts.json, voice parts 001-003 + parts.json, vcam zip, acquisition manifest, SHA256SUMS. Full zips intentionally absent (2 GiB ceiling). Every asset verified by public re-download + SHA-256 (`verify-download-final.log`, VERDICT: ALL ASSETS VERIFIED). In-app update feed `releases/latest/download/fluxform-acquisition-manifest.json` serves product version 2.0.1, build_id `core-win64-20261222T000809Z`, components core(2)/voice(3)/vcam(1).
- Voice payload carried byte-identical from v2.0.0 (no restamp needed: combined validation proved compatibility empirically). Torrent metadata in the acquisition manifest regenerated for the new core; voice/vcam torrents unchanged-content.
- Website: `FLUXFORM.LIVE/src/config/release.ts` updated to v2.0.1 (installers, base+voice multipart packages, parts manifest hashes) plus seven user-facing copy references. Validation repairs that were stale since the v1.x era, all required for any green run: `validate.mjs`/`browser.mjs` completeBundle assertions removed (the bundle channel is fully retired in v2.x; only orphan CSS remained), browser.mjs installer href pins moved deffy.me v1.1.1 -> GitHub v2.0.1 (per-release lockstep step documented at line 526), workspace capture expectation updated to `workspace-rc1-refinement-1440.webp` (rc1 capture naming), `release.mjs` synthetic fixture moved to the GitHub URL shape and `installerDownloadPath` in release.ts parameterized by the item's own version (the hardcoded tag was a per-release footgun). eslint ignores extended for the archived deployment snapshots `FLUXFORM-LIVE-v*/` + `deffy-me-v*/`.
- Website evidence: typecheck, lint, build+prerender, validate.mjs, release.mjs, browser suite (7 viewports + interaction + cross-browser firefox/webkit, zero failures) and hero animation sampling all pass with the v2.0.1 metadata. Deployable tree `FLUXFORM.LIVE/dist/` (253 files, 12 MB) verified to carry correct v2.0.1 URLs/hashes with zero stale v2.0.0 references. Production upload to Neocities remains owner-performed per DEPLOYMENT.md. Playwright pinned engines (chromium 1193, firefox 1490, webkit 2203) had to be installed fresh — `npx playwright install chromium firefox webkit` in FLUXFORM.LIVE.
- Installer execution limitation stands (dossier §6): NSIS/WiX installers were not executed end-to-end on a real machine — fixed `$PROGRAMFILES64` targeting would have endangered the working installation. All embedded payloads are harness-validated and installer statics verified.

## v2.0.2 in-progress: CHRONOTRIX restyle acquisition + subject picker (2026-12-22)

- **Transform snapshot staging**: staged identity snapshots now write beneath `chronotrix\jobs\.snapshots\` instead of `chronotrix\`. Machine installs grant `BUILTIN\Users` Modify only on the jobs wedge (`packaging/installer/Acquisition.cs` `GrantUserStateAccess`); the shipped worker directory itself is read/execute, so every Transform/Restyle-Transform job died at creation for non-elevated users on installed builds. Queue listing only admits 32-character directory names, so the `.snapshots` residue wedge is invisible to it.
- **In-app local-restyle acquisition**: the restyle settings dialog carries an "Install local restyle…" action (visible only when something installable is missing) with confirm + byte-progress dialog driving the two worker commands. The host parses `runtime_ready`/`model_ready`/`depth_model_ready`/`missing_modules`/`cuda` separately — `RenderRestyleProblem` copy distinguishes "runtime not installed" (offer install), "models not installed", "depth model not installed" and the CUDA-less case ("needs an NVIDIA CUDA GPU", cloud suggested instead of a pointless install loop). Post-install verification re-runs `hello` and reports the CUDA-but-otherwise-successful outcome honestly.
- **`acquire-runtime` worker command**: provisions CUDA torch 2.7.1+cu128 (pinned SHA256/bytes, direct download.pytorch.org wheel) plus the pinned diffusers overlay (`diffusers==0.39.0 transformers==4.57.6 accelerate==1.10.1 huggingface-hub==0.36.2 opencv-python-headless==4.12.0.88 fal-client==1.0.3 pillow==12.3.0 sentencepiece==0.2.3`) into `%LOCALAPPDATA%\FLUXFORM\chronotrix\restyle-runtime` (`FLUXFORM_CHRONOTRIX_RESTYLE_RUNTIME` overrides). The overlay is user-writable by construction — machine-install runtimes under Program Files are not, and the per-account managed runtime is replaced wholesale on upgrade, so neither may own the multi-GB stack. Worker startup discovers the overlay only when its `restyle-runtime.json` manifest exists; the manifest is written last, so partial installs are never importable.
- pip bootstrap zipimports its own pinned wheel (`python pip-25.0.1-py3-none-any.whl/pip install …` works on the pip-less managed runtime — verified). accelerate carries a hard `torch>=2.0.0` dependency and **pip ignores `--target` contents during resolution** (empirically: a satisfied dep in target is re-pulled newest from PyPI), so torch+packages must install in ONE pip pass with the wheel as a direct candidate — split passes or `--upgrade` drift torch to the cpu build (measured: 2.7.1+cu128 clobbered to 2.16.0+cpu). Earlier torch content is wiped before the pass; verification runs isolated (`-I` + overlay path only) and must report the pinned version string, CUDA availability informational only.
- Downloads keep a persistent cache `restyle-downloads\` beside the overlay — byte-level resume only works because `.partial` files survive interrupted runs there; the torch wheel is deleted after verified success to reclaim 3.3 GB. `_download_pinned` hash-verifies pre-existing artifacts and skips re-download.
- **`acquire-restyle` per-file byte progress**: HF acquisition enumerates `model_info(files_metadata=True)`, downloads file-by-file with resume and reports `acquire-progress` rows carrying `phase/detail/bytes_done/bytes_total`; already-complete files skip by size. `emit()` in worker.py is now lock-guarded because download watchers report from threads.
- **Probe frame counts**: `media.probe(count=True)` reports per-video-stream `frames` + `frames_exact` — container-declared counts preferred, exact demux counting budgeted at 20 s per undeclared stream, rate×duration estimate (marked inexact) as fallback. The host caches counts per stream index and surfaces "of N (/estimated)" in the edit-selection preview strip and subject picker, bounding frame navigation.
- **`source-frames` batch command**: decodes one presentation-order pass and emits up to 32 consecutive frames from a start ordinal — anchor stepping stays linear instead of quadratic (single-frame extraction re-decodes from zero per frame, the deliberate exactness contract since ordinals are defined by the decode sequence). Rows carry pts/time + base64 jpeg; a trailing `source-frames-batch` row carries the source byte/mtime stamp for change detection.
- **Subject picker redesign**: auto-loads on open (no Load frame button), FluxSlider scrubber synced bidirectionally with the frame number box, Prev/Next buttons, Left/Right arrow stepping (Shift=±10, suppressed inside text inputs), a 16-deep bitmap cache with distance eviction, eager display of the requested frame as soon as its row streams (the batch starts exactly at the requested ordinal), click-to-mark percentage positioning retained, double-click an anchor row to jump to its frame. Harness contract preserved: direct-child `RenderPreview`/`FluxList`, X/Y `FluxNumberBox` accessible names, draft-on-value-change, Confirm commit — `--render-test` `subject_picker` passes.
- **Analyzing-phase progress**: heartbeat rows now carry `analyze_phase`/`analyze_done`/`analyze_total` (total omitted when indeterminate) while the job state is `analyzing` — before the first commit flips state to running, that phase covers the whole-file sha256 (`hashing source`, byte-exact), the full decode validation pass (`validating frames`, declared-or-estimated total), model load + one-time GPU warmup (`preparing renderer`, inherently indeterminate — cuDNN autotune emits no progress), the first uncommitted frames (`rendering first frames`, exact total captured by the validation pass) and restyle first-chunk diffusion steps (`diffusing first chunk`, exact step counts from the backend callback). The host consumes heartbeat rows in `RenderRunSelected`'s progress callback (previously dropped), keeps a per-job-id detail map, paints the percent into the queue row's frames column during analyzing (capped at 99 — estimates can undershoot) and composes phase-specific copy in the status line. Heartbeats only flow to the attached run — there is no detached-observer channel by design. `sha256()` grew an optional progress callback; the validate_source ordering (path/size checks before hashing) must be preserved.
- **Queue entry removal**: new `discard` worker op — lease-held, refuses ACTIVE states (pause/cancel first), reclaims a stranded `.chronotrix-<id>.part.mp4` staging wedge at the destination, then empties the job directory and removes it. The published export is the operator's artifact and is never touched. Structural detail: `job/lease` is open for the whole lease block, so `shutil.rmtree(job)` inside it always fails on Windows — children are deleted inside the block and the husk (`lease` + `rmdir`) is removed after release. Host side: a "Remove" bottom-row button (enabled for any non-active selected job, resumable states get the cache-loss warning in the confirm dialog) plus a queue context menu ("Remove entry" / "Clear finished entries" — right-click auto-selects via FluxList's any-button `IndexFromPoint` selection). Clear finished covers completed/canceled/failed only — queued/paused/interrupted stay actionable. The `discarded` event row carries no job summary; the host removes rows locally on command success.
- **Running-state progress + live output peek**: the analyze-detail heartbeat contract extends to `running` — the VACE backend's per-step diffusion callback (`diffusing chunk — step N of M`) now surfaces in the status line during chunk inference, closing the ~20-30 min "frozen committed counter" window between chunk-boundary unit commits. New `latest-frame` command serves the newest committed frame: unit `.frames` are atomic (.part→fsync→rename) so mid-job reads are consistent; it walks the last unit's headers, zlib-decodes the final block, and returns `media.frame_jpeg`. The host fetches it on every committed-advance job event during a run (plus once on completion), serialized by `renderPeekBusy`, and paints it into the source-preview monitor stamped "Live output · frame N"; `renderLiveOutput` suppresses the anchor overlay on processed frames and clears when the user scrubs a source frame again.
- **Cloud backend collapsed**: the fal.ai LTX choice is no longer a co-equal dropdown item — a small "…" button in the Backend caption corner reveals it (`cloudRevealed`, starts true only when the saved backend is already cloud). The upload/charge consent toggles now show ONLY while the cloud backend is the selected choice — they were previously visible for local users. Saving a hidden-cloud selection persists local and clears consent flags naturally.
- **Fingerprint**: `RELEASE_2_0_1_PREDECESSOR` admits v2.0.1-shipped jobs (hashes verified against the installed v2.0.1 copies). The delta is acquisition/probe-surface only — no render/extraction/tracking behavior change — so admission gates on byte-identical `transform.py`/`subjects.py` and covers every workflow, matching the judgment-encoding precedent of the STANDARD tables.
- **Close-with-active-render guard**: the render worker is deliberately NOT killed on host exit (the `run` progress callback passes no cancellation token, so `RenderCommand`'s `process.Kill` path never fires) — closing the app orphans the worker, which keeps rendering invisibly. Committed `.frames` units and the checkpoint are atomic (.part→fsync→rename) so nothing corrupts either way; `RenderConfirmClose` in `RenderWorkspace.cs` hooks `ClosePortal` (before the draft prompt, only when `renderActiveId != null` and not already approved) offering pause-and-close (signal then re-close — the worker stops at its next `check()`, worst case one diffusion step), close-anyway (explicit orphan), or stay-open. The one-shot approval flag `renderCloseApproved` resets in `RenderRunSelected` so a stale approval can never bypass a later run's guard, and prevents double-prompting through the exit-fade re-entrant close.
- **Chunk-indexed progress**: heartbeat detail now carries `chunk`/`chunk_total` alongside the diffusion step (1-based, `chunks` persists in job state as `restyle_chunks` so resumed jobs continue numbering) and `frames` (exact source total) rides every heartbeat once known; the worker persists `total_frames` into job state at the end of the validation pass and `summary()` exports it, so queue rows carry exact totals for any listing client. Status line composes `N saved frames · chunk K of M · diffusion — step S of T`.
- **Render Studio surface redesign**: layout grew a seventh row — the hero band (row 3, height 0 when idle, 76/62 compact) between compose and queue. It appears while any job is analyzing/running/finalizing — tracking `renderActiveId` first, falling back to adopting any live row (covers orphaned-but-alive workers whose lease is still held, which `queue_rows` reports in their true active state) — and carries: title (file · workflow), a `RenderProgressBar` (extended with a `Trail` segment — a dimmer in-flight extension past the committed fraction mapping diffusion-step progress within the current chunk, so the bar never visibly freezes during the ~20-30 min between commit bursts), the shared `RenderProgressDetail` line, and Pause/Cancel bound to the ACTIVE job rather than the selection (fixing a latent signal-the-wrong-job hazard). Fraction precedence: analyzing uses analyze done/total (indeterminate pulse when total-less, e.g. GPU warmup), running uses committed/total_frames. `renderLive` (per-id committed/frames from heartbeats) freshens row data between commit events; entries are dropped on discard. Bottom actions collapsed from eight peer buttons to three: Add to queue (primary), Run (accent), "Job actions" overflow menu (Reveal/Compare/Clear cache/Remove/Clear finished, enablement computed on menu Opening — mirrors the retired buttons' `RenderButtons` rules; the queue right-click menu is unchanged). The compare harness path now checks state directly and calls `RenderCompareOutput()` instead of PerformClick on a deleted button. Queue rows paint a thin committed-fraction strip along their foot for running/finalizing jobs with a known total. NOTE: the codebase targets pre-C#-6 — no `?.`/`nameof` — and `src/*.cs` files are CRLF; python-based edits must not normalize line endings.

- **T1-T6 polish batch (2026-12-23)**: queue-time projected cost, decode-phase progress, depth VRAM accounting, anchor-cost honesty, sample cancellation, cloud billing language.
  - **Queue rows project cost**: `PaintRenderRow` is now an INSTANCE method (needs calibration fields) — the committed cell for queued restyle jobs shows `~XhYm` projected from measured calibration × exact `total_frames` + anchor seconds. Only measured numbers are ever shown; unmeasured hardware keeps the generic dialog warning instead of an invented figure. `RenderProjectedDuration` formats via total-minutes rounding (naive h/m composition renders 3599.6s as "0h60m").
  - **Decode/finalize stages are named**: `restyle.py` `iter_sequence`'s `step_callback` emits `{"stage": "decoding"}` when the final diffusion step completes (the pipeline's internal VAE decode follows inside the same call — previously the surface froze at "step 40 of 40" for minutes), and `finalizing-chunk` after pipeline return. The worker progress wrapper maps both into `self.analysis` PRESERVING the completed step count (`render_eta` reads it for the in-chunk fraction; its startswith gate now covers diffusing/decoding/finalizing). Heartbeats carry the phases generically; the host running-branch renders them with chunk numbering. step_callback indexing is 0-based with `int(step)+1` as display — proven by production's correct "step 40 of 40".
  - **Depth-mode VRAM accounting**: the residency decision adds ~1 GiB for the depth estimator when `control_mode == "depth"` — it loads after the decision and was previously unaccounted in the margin.
  - **Anchor-cost honesty**: `ensure_restyle_anchor` times generation into `self.anchor_seconds`; `write_restyle_calibration` records it and merge-preserves the last measurement for jobs that reuse an anchor (hardware-bound, not job-bound). The cost note surfaces it as a measured one-time clause.
  - **Sample cancellation**: `renderSampleCancel` CTS — the job-menu item flips to "Cancel sample render" while sampling (RenderCommand's token kills the process; the only artifact write is atomic tmp+replace), and host close cancels in-flight samples since unlike real jobs they cannot be resumed.
  - **Cloud billing language**: "(paid)" replaced with factual "billed per render" phrasing across the dropdown choice, footer action, and tooltip — no hardcoded dollar amounts anywhere (staleness risk).
  - **T7 reference-slot seeding REJECTED by owner decision (2026-12-23)**: the research-grade idea of seeding Wan VACE's pure-noise reference latent slots with encoded references (to cut the ~10% noise contamination `temporal_reference` carries into post-first chunks) will not be pursued — it deviates from diffusers' reference behavior and the contamination is evidently dominated at production chunk lengths. Production reference handling stays as diffusers intends.

- **Fast single-face pass + transform throughput evidence (2026-12-23)**:
  - **The anchorless guard path silently failed real content**: `SubjectGuard` latches permanently on the first violation — measured on real single-face footage: 129/561 frames (23%) passed through unswapped. The fast pass replaces it (opt-in `--fast-single-face`, refuses subject anchors as contradictory): per-frame exactly-one-face admission with NO latch (violating frames pass through, swapping resumes when clean — detection runs every frame because NEOTRIX requires `detector_cadence=1`, so the count check has no exposure window), plus a 3-frame swap-opacity crossfade at boundaries (both streams derive from the same frame, so the blend is an aligned cross-dissolve, never a misregistration). Measured coverage: 561/561.
  - **Transform per-frame cost decomposition (720p, RTX 4060 Ti, measured via transform-profile.json instrumentation — dumped every 32 frames because the adapter KILLS the child rather than closing stdin)**: swap 47ms (62%), finish 21ms (28%), detect 7.6ms (10%), write+verify <1ms; ~25ms/frame pipe+sync overhead outside the subprocess; ~67ms/frame CPU overhead (compression/decode/convert/cache) fully serialized with the GPU round-trip in the synchronous wire protocol.
  - **Dead levers, measured**: bf16_safe 44.6ms vs fp32 47.0ms swap (fp32 convs already run TF32 on Ada — precision is not the constraint); fp32_graph 44.7ms (not launch-bound either). Detection cadence skipping saves ≤5ms/frame. Do not retry these expecting meaningful wins.
  - **Compression offload**: unit-cache zlib compression (level 1) is submitted to a single-worker pool at frame time and resolved in commit — overlaps the CPU deflate with the next frame's GPU round-trip. commit() transparently resolves futures vs ndarrays; write order and budget accounting unchanged.
  - **VRAM coexistence fix (root cause of `[Errno 22]` job deaths)**: the residency decision now accepts `vram_reserve_bytes`; worker passes 3 GiB for restyle-transform because the simswap subprocess (~2-3 GiB measured) coexists with the diffusion backend for the whole job — without it a resident pipeline plus the transform child overcommit the card and the first heavy allocation after chunk zero kills either process. `DOT_FLUX_RESERVE_MIB`/`DOT_FLUX_PROFILE=coexist` exist in the vendor fluxcore layer (discovered late) but govern the swap core only.
  - **FluxToggleRow layout trap**: the label is owner-drawn in OnPaint — never set `AutoSize = true`, the row shrinks to the switch control alone and the text clips away invisibly. Width must be explicit (`Ui.S(46) + TextRenderer.MeasureText(...)`).
  - **Crossfade asymmetry**: fade-IN works (swap resumes blend in over 3 frames); fade-OUT hard-cuts because a violating frame has no swap output to blend — brief dropouts instead dip swap strength, which reads as a soft pulse. Deliberate v1 behavior.
  - **Audio verification redesign (the finalize-killer)**: `media.verify` previously hashed raw packet pts/dts structure — but the mp4 muxer normalizes AAC priming into edit-list form on write (collapses the pts-dts gap, first output pts goes negative), so every camera clip with primed audio (start_time ~32ms offset) failed finalization with "Audio stream copy could not preserve packet payload or timing" AFTER all frames committed. The redesigned `audio_signature` separates exact invariants (payload bytes, packet count, shift-invariant per-packet rhythm) from representation (the priming structure is never hashed) and anchors absolute sync on edit-list-aware `stream.start_time` with a 5ms tolerance (measured muxer quantization: 0.94ms; genuine sync defects are whole frames, tens of ms+). Round-trip-verified on real camera footage: 924/924 packets exact; wrong-clip negative control correctly refuses. `AUDIO_VERIFY_PREDECESSOR` admits fast-pass-build jobs.
  - **Live-grade reality**: "live does 30fps" is perceptual, not literal — the same chain costs ~72ms/frame inside the subprocess on this card in EITHER path; live sustains fluidity by dropping work a file export cannot drop. Realtime file export of the full-quality chain is not physically available on this hardware class; the wins are overlap and honesty.

## diffusion speed optimization + expectation surfacing (2026-12-22/23, shipped in v2.0.2)

- **cuDNN attention priority** (`restyle._attention_priority`, wraps the single `self.pipeline(...)` diffusion call): this torch build (2.7.1+cu128) ships NO flash kernel, so default SDPA priority serves Wan's attention shape (batch 2, heads 12, seq ~31.7k, dim 128, bf16) with mem-efficient attention. Measured clean at that shape: cudnn 208 ms/call, default-auto 365 ms — cudnn runs near the bf16 roofline yet the default priority never picks it (mem-efficient outranks it). `sdpa_kernel([...], set_priority=True)` is required — passing the backend list WITHOUT `set_priority=True` does not reorder anything (measured). The chain degrades gracefully on builds without cudnn. Worth ~5 s/step of the ~28 s/step total win; output at the reference shape is bit-identical (checksum match across 4-step diffusion — numeric differences do not appear even after cascading).
- **VRAM-adaptive residency** (`WanVACEBackend.load`): whole-model cpu offload costs ~23 s/step in PCIe block swapping — the DOMINANT cost, not attention. The pipeline (`text_encoder=None` — prompt embeds are precomputed/cached as safetensors, so the pipe is just transformer+VAE, ~3 GB resident) now stays CUDA-resident when `mem_get_info` free VRAM after `empty_cache` covers the job's worst chunk shape: need_GB = 3.0 + 9.5 x (frames x inner_w x inner_h)/(81 x 832 x 464) + 1.0 margin, calibrated on the 16 GB reference card at the max-quality shape. Below budget it keeps model cpu offload — low-VRAM cards lose residency but still gain cudnn attention. Combined validated result at the reference shape: 58.3 -> 30.4 s/step steady (~48%), output checksum bit-identical. A 3 h restyle becomes ~1.5 h.
- **Benchmarking traps**: kill every bench python process before probing (a live one hogs 12 GB/100% GPU and doubles measured times); the user's unrelated pythonw.exe (Zwoop run_diffy.pyw) eats ~3.3 GB GPU persistently — use Get-CimInstance Win32_Process for cmdlines since pythonw hides them; first diffusion step is 4-8x steady-state (VAE/warmup) — never include it in per-step means; tiny-shape SDPA probes do NOT predict the 31.7k-token behavior (kernel selection is shape-dependent).
- **Practice preview** (`worker.py sample <job> [--frame N]` + host job menu "Render sample frame…"): diffuses 9 consecutive source frames through the job's own config at full pipeline quality. Refuses non-restyle workflows, cloud backend, and ACTIVE jobs (GPU contention). Anchor generation is SHARED with the real job (`restyle-anchor.png`) — sampling a queued job produces work the real run reuses, never repeats. RenderJob is side-effect-free on construction; sample never calls save(), so elapsed/state are never polluted. Host stamps the preview "restyle look only — face transform not applied".
- **Elapsed/ETA**: `RenderJob.check()` accumulates `state["elapsed"]` (honest active-compute seconds — pause exits the process so paused time never counts; persists in state.json across resume). ETA engine: chunk_wall average per-chunk time x remaining chunks (minus in-chunk progress fraction) when a chunk has completed, else step_rate x remaining steps. Heartbeats carry `elapsed`/`eta_seconds`; host extrapolates between heartbeats via receipt tick and ticks a 1 s `renderClock` (created lazily, gated by hero visibility). Cost honesty: hello capabilities carry `renderRestyleCalibration`; the restyle settings dialog + quality note surface measured per-chunk cost.
- **Reference-slot contamination (measured 2026-12-23)**: Wan VACE reference images enter the latent stream as pure-noise slots prepended to the temporal lattice (`initial_latents`). At production chunk lengths (73-81 frames, ~1/20 lattice share) output is clean, but at preview lengths (9 frames, 1/4 share) the noise slots poison color convergence — output renders as chromatic rainbow noise while structure stays pinned by the control video. Evidence matrix on the same 9 frames/seed/steps: with reference = severe noise, without = fully clean; production raw restyle frame (restyle-last.frame, pre-transform) = clean. Any future short-length use of this pipeline (previews, tests, probes) must drop the reference; the anchor path itself is unaffected because it generates with reference_count 0.
- **Fingerprint**: `V2_0_2_PREDECESSOR` admits v2.0.2-shipped jobs (hashes verified byte-exact against dist). The v2.0.3 delta is reporting/metadata-only in worker.py; restyle.py's numeric drift (attention backend) cannot straddle a resume boundary because chunks commit atomically — interrupted chunks restart whole. Line-ending hazard per file: worker.py is uniformly CRLF, restyle.py/media.py are LF — normalize triple-quoted replacement blocks per-file or the fingerprint noise becomes review-hostile.

## v2.0.2 release closeout evidence (2026-12-23)

- Candidate: `core-win64-20261223T185023Z`. Full qualification matrix, security notes and rollback procedure: `C:/workspace/release-pipeline-202/RELEASE-DOSSIER-v2.0.2.md`.
- Validation on the final candidate: core public-core 11/11; combined clean-extraction base+voice 12/12 with `voice_packaged` rc=0; `--authoring-test` passed 140 cases on the hash-identical final binary; `verify_prismatix` 173/173; `verify_acquisition` 12/12; `verify_torrent_sharing` 5/5; `verify_installer_packaging --require-artifacts`, `verify_release_hygiene`, `verify_vcam`, maintenance lifecycle 16/16, subject logic 28/28 + GPU suite, chronotrix colorimetry all pass. Release gate: VALIDATED.
- Four real fixes landed in the v2.0.2 delta during qualification: (1) portable-build cleanup contract extended to `.bak` backups, inherited `vcam` payloads and `torrent-state` — the first candidate leaked development debris (hygiene regression added); (2) build provenance hashing restricted to the shippable content set — mutable staging diagnostics raced input hashing and killed a mid-build candidate; (3) `RenderWorkspace` job-detail dialog converted from stock `FormBorderStyle.FixedDialog` to the conformant explicit min/max sizing idiom (prismatix regression); (4) audio finalization verification redesigned — the muxer legitimately rewrites AAC priming into edit-list form (measured 0.94 ms effective shift), so packet payload/count/rhythm are still compared exactly while the sync anchor uses edit-list-aware `start_time` with 5 ms tolerance; primed camera footage that v2.0.1 refused now finalizes, with exact-corruption negative controls still failing closed.
- Combined-validation fixture lessons: the core-mode combined tree validates the artifact as shipped — restricted GPEN implementation files must be ABSENT (core_degradation proves the degraded contract) and visual checkpoints unprovisioned (their presence flips the check into the adaptive branch that expects working degraded inference). `rmvpe.pt` (pin `6d62215f…`) is provisioned into the voice tree exactly as first-run setup would. `heartlink.stage` verifies restricted files only when `face_model`/`face_enhancement.py` exist — empty leftover directories flip that conditional and fail opaquely. spectrix_audit's paint-stress assertion is load-sensitive (0.94 vs 0.95 animation deadline) — run the validation on a quiet machine.
- Voice robustness observation (carried payload, not a v2.0.2 regression): in one of four combined-validation runs the missing-index case observed an environmental worker restart after which conversion did not resume within the 60-second case window (fail-closed output held throughout — privacy contract intact). The same case passed in every other run including isolated reproduction with zero restarts, and the failure-recovery proof passed in the affected run itself. The voice payload is byte-identical to v2.0.0/v2.0.1 — behavior unchanged for existing users; documented as a lineage robustness item for future hardening.
- Voice and vcam payloads carried byte-identical from v2.0.1/v2.0.0 (hash-pinned admission covers the shipped descriptor through 2.0.2; installers restamp at install time). No re-download needed on upgrade.
- Publication: GitHub release `v2.0.2` published (not draft, marked latest) with 12 assets. Full zips intentionally absent (2 GiB ceiling). Every asset verified by public re-download + SHA-256. In-app update feed serves product version 2.0.2, build_id `core-win64-20261223T185023Z`.
