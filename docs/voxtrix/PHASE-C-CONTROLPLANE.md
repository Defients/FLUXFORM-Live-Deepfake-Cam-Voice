# VOXTRIX Phase C — Control-plane integration evidence

Date: 2026-12-01. Implements ADR-002.

## Components delivered

1. **`voxtrix-host`** (`voxtrix/native/voxtrix-host`): the single native process the FLUXFORM
   shell owns. JSON-lines control plane over stdin/stdout, protocol_version 1, commands
   handshake/configure/start/stop/set_voice/get_telemetry/ping/shutdown. Audio never crosses
   this channel. Real mode drives device capture/render through `AudioEngine`; synthetic mode
   drives the same production `Pump` + `NeuralLink` against a generated voice-like source with
   realtime pacing — validating the full conversion path where capture endpoints are blocked.
2. **Live voice control**: `NeuralLink::set_voice` → atomically-shared parameters → bridge
   thread writes per-block shared-memory fields → worker diffs/applies at block boundaries
   (pitch/formant/index/rms/threshold/f0-method, no restart).
3. **Neural telemetry** in the engine: state/infer-ms/blocks/underruns published from the pump
   into `SharedTelemetry` for both modes.
4. **`src/Voxtrix.cs`**: the C# client compiled into FLUXFORM.exe, mirroring Engine.cs
   conventions (ProcessStartInfo without shell, stderr diagnostic tail, bounded command
   timeouts, thread-safe pending-command correlation, telemetry event).

## Validation evidence

### Rust-side protocol checks (`tests/voxtrix_host_check.py` → host-protocol-report.json)

**20/20 passed** with the real RVC worker and user model, including:
- handshake accept/reject, ping/pong, malformed JSON and unknown command rejection
- start-before-configure correctly rejected
- synthetic realtime start; neural ready after model load; conversion blocks accumulating
- inference 21.5 ms per 130 ms block within budget
- output underruns accumulate only during worker load (fail-closed silence) and stop
  completely once ready — equilibrium confirmed
- live voice retune acknowledged and conversion continues across it (blocks 64 → 103)
- clean stop/shutdown, exit code 0

### C# client checks (`tests/VoxtrixHostCheck.cs` → csharp-client-check.log)

The production `VoxtrixHost` class compiled into a harness and driven end-to-end against
the real host process — see log for final results.

### FLUXFORM shell build

`Build.ps1` passes with `src/Voxtrix.cs` added: `dist\HEARTLINK\FLUXFORM\FLUXFORM.exe` builds
cleanly (518,656 bytes). C# language level is C# 5 (.NET Framework 4.0 compiler) — the client
is written conservatively to match.

## Honest remaining gaps

1. **No UX surface yet**: Voxtrix.cs is a validated client library; wiring into Studio/Settings
   panels, identity documents, and device pickers is not begun.
2. **Real-device mode unvalidated here**: capture endpoints blocked (E_ACCESSDENIED);
   `start` without `synthetic` will surface the environment error through telemetry/acks —
   correct behavior, but hardware validation is owed.
3. **Virtual-cable routing** undelivered: user/installer responsibility documented in ADR-002.
4. **Worker crash restart** policy not yet implemented in the bridge thread (host reports
   failed state; manual restart required).
5. **GPU contention** with the visual pipeline unmeasured — both engines on one RTX 4060 Ti.
6. HuBERT/ContentVec owner sign-off and CUDA redistribution review remain open;
   RMVPE is no longer shipped and is user-acquired through the pinned verified
   helper documented in LICENSE-AUDIT/GETTING-MODELS.

## UX integration (2026-12-01, later pass)

Voice workspace wired into the FLUXFORM shell:

- `src/VoiceWorkspace.cs` — Voice workspace surface: engine/conversion/performance/health
  telemetry cards updated in place from host telemetry, voice model + retrieval index pickers,
  PrecisionControl commit-style controls for pitch (±24 semitones), formant (±4), retrieval
  influence (0–1) — all applying live without restart; synthetic-source toggle; start/stop.
- Navigation: "Voice" workspace with a microphone glyph added to the shell ribbon
  (FluxIcon.Voice, workspaces array, surface dispatch).
- Preferences: voice model/index paths, pitch/formant/index-rate and synthetic-source choice
  persist in `settings/heartlink.xml` with strict validation matching existing conventions.
- Lifecycle: VoiceShutdown on form close disposes the host (fail-closed; no shell-side audio
  fallback ever attempted).
- `FLUXFORM.exe --voice-test <model-or-empty> <result.json>`: headless validation hook in the
  house test pattern — renders the Voice surface, exercises handshake/configure/synthetic
  start/neural readiness/block accumulation/live retune/stop and writes a JSON verdict.
- FLUXFORM.exe builds cleanly with all wiring (Build.ps1 passes).

Result: **passed** — `tests/generated/voxtrix-neural/voice-test-result.json`:
surface rendered, handshake accepted, synthetic realtime conversion ready, 46 blocks
converted at 21.4 ms/block inference, live retune applied and conversion continued
(46 → 67 blocks), clean stop. The complete chain — product shell UX wiring → C# client →
voxtrix-host → shared-memory bridge → isolated RVC worker — is validated end-to-end.

One integration bug was found by this validation and fixed: `VoiceFindFile` used
`File.Exists`, which is false for directories, so the `rvc_core` directory resolved to a
nonexistent dist-relative path and the worker could not import its inference tree. Fixed
by accepting directories in resolution; the failing worker traceback was captured in the
bridge log, demonstrating the error-surfacing path works as designed.

## RESONANCE IDENTITY integration addendum (2026-12-01, final pass)

FLUX//IDENTITY is now voice-aware instead of treating VOXTRIX as a separate global tool:

- Identity schema v2 adds a strict optional `voice` object: `.pth` model reference,
  optional `.index` reference, pitch/formant/retrieval/RMS mix, block/crossfade/extra
  geometry, latency blocks, noise suppression, echo cancellation and voice output delay.
  Visual-only identities continue to be written as schema v1 for compatibility.
- Voice files remain external user data. They are never embedded in portable identity
  exports, copied by relink operations, bundled with FLUXFORM, or executed at import time.
- The save dialog makes voice inclusion deliberate. Updating an already voice-managed
  identity refreshes its voice state; updating a visual-only identity asks before adding
  voice. Voice settings can be removed explicitly, returning the document to schema v1.
- Applying an identity never starts microphone capture by itself. Idle voice state is
  restored as configuration only. If conversion is already running, live-safe fields use
  the existing `set_voice`/`set_chain` path; model/index/quality geometry uses
  stop → configure → start through the same fail-closed host lifecycle.
- Voice-managed identities participate in dirty state, update/revert, rollback,
  duplicate, import/export, wardrobe cards, editor details, missing-voice badges and
  model/index relink repair. Missing voice assets block application rather than silently
  producing the wrong persona.
- The Voice workspace now exposes and persists RMS mix (`voice_rms_mix`) through the
  already implemented host/worker protocol field. The `voice_block_ms` preference range
  was corrected to accept the UI-supported 250 ms maximum.
- Runtime preflight now reports missing host/python/worker/RVC-core paths explicitly
  before conversion start instead of allowing a cascade of process errors.

Validation evidence:

- `Build.ps1` passes after all shell/schema changes.
- `FLUXFORM.exe --test` passed with the extended identity-store harness: visual-only
  schema v1 compatibility, schema v2 voice round trip, voice asset detection, rejection
  of voice in schema v1, wrong types, unknown voice members, traversal and empty model
  references, plus the existing synthetic GUI/privacy cases.
- `FLUXFORM.exe --voice-test <VOICE-MODELS>\RVC1\model_dir\45\model.pth
  tests\generated\resonance-voice-identity-test-v2.json` **passed**:
  synthetic realtime conversion ready; 33 initial blocks at 21.493 ms inference/block;
  schema v2 round trip true; live identity application restored pitch 5.0, RMS 0.65 and
  30 ms voice delay while conversion continued (33 → 55 blocks); configure-time identity
  geometry restart applied 60/40/250/1; neural became ready again; conversion continued
  after restart (12 → 60 blocks); clean stop; and a final idle-shell identity application
  restored pitch configuration without restarting audio (`idle_apply_did_not_start_audio:
  true` in `resonance-final-voice-test-v2.json`).

Remaining boundaries are unchanged and must not be overstated: real capture endpoints
remain environment-blocked here; virtual-cable receiver behavior, long-run hardware
stability, GPU contention and end-to-end lip-sync are not validated by the synthetic
test. The portable tree is still not a self-contained voice runtime package; parent-walk
discovery of the development tree is not portable validation. HuBERT/ContentVec
owner sign-off remains open; RMVPE is no longer shipped and is user-acquired via
the pinned verified helper.
