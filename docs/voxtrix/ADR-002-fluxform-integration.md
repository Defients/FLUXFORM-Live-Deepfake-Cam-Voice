# ADR-002: FLUXFORM voice-integration control plane

Status: proposed (2026-12-01). Supersedes nothing; complements ADR-001.
Depends on: validated Phase B evidence (PHASE-B-VALIDATION.md).

## Context

FLUXFORM is a C# WinForms shell (`src/`) that already owns a proven worker pattern for the
visual pipeline: `Engine.cs` launches Python workers with `ProcessStartInfo`, transports
frames over shared memory (`ShmTransport.cs` ↔ `engine/shm_transport.py`), versions the
protocol explicitly (`--protocol-version`), and fails closed (no raw frames into output on
worker death). VOXTRIX audio must integrate consistently with that pattern rather than
inventing a second control philosophy.

The validated audio stack is: Rust realtime engine (`defreal-audio` pump + `NeuralLink`)
owning the Python RVC worker over shared memory/events. Capture endpoints are blocked in
the current development environment, so end-to-end device validation is deferred; structural
integration and synthetic validation are the available evidence here.

## Decision

1. **C# never talks to Python audio workers directly.** The shell owns exactly one native
   process: `voxtrix-host.exe` (Rust, built from `voxtrix/native`). The host internally owns
   the audio engine and the RVC worker lifecycle.
2. **Control channel:** JSON-lines over stdin/stdout with an explicit `protocol_version`,
   matching the existing HEARTLINK worker conventions (version negotiation at launch,
   bounded messages, heartbeat, deterministic shutdown command). Commands: configure,
   start, stop, set_voice (pitch/formant/index/rms/profile), set_devices, get_telemetry,
   shutdown. Telemetry events stream upward: state, underruns, neural health, latency,
   worker inference timing, failure causes.
3. **No audio over the control channel.** Audio stays inside the native engine and its
   shared-memory worker transport. The control channel carries lifecycle/params/telemetry only.
4. **Fail-closed voice semantics mirror the visual pipeline:** worker death, engine death,
   or transport failure produce silence (or engine stop) — never raw microphone passthrough — The single deliberate exception is the operator's opt-in ambient
   passthrough (voice tuning): conversion blocks the host-side speech-absence
   gate proves voice-free substitute the input block itself INSIDE the healthy
   conversion output — never around it, so failure paths stay silent exactly as
   before, and the substitution is sample-aligned with the conversion stream
   (worker-side, wire protocol v2). The residual leak surface is speech the
   classifier mistakes for noise (whispers, unnaturally steady monotone
   humming); the feature is session-only, never identity-authored, default off,
   and telemetry-visible exactly while raw room sound is on the wire.
   with the UX surfacing state distinctly (converting / degraded / silent-safe / error).
5. **Identity model:** voice parameters (model reference, pitch, formant, index ratio,
   rms mix, quality profile) become part of the FLUXFORM profile/identity document so a
   visual+vocal identity is recalled atomically. User model files remain user data;
   the reviewed `voxtrix/voices/deffy` starter voice is the sole bundled fallback and
   every model is still preflighted by `model_security` inside the worker.
6. **Output boundary:** the transmission endpoint (virtual cable) is selected as the
   engine output device; monitor/headphone tap uses the existing DefReal monitor branch.
   Cable installation/routing remains a user or installer responsibility.

## Consequences

- A native crash is contained to the host process; the shell survives and can offer restart.
- Python audio worker crashes are contained inside the host; host reports degraded state.
- Live parameter changes initially require block-boundary application; seamless live
  retune (crossfaded model swap) is a hardening item, not launch-critical.
- GPU contention with the visual engine must be measured before defaulting both to CUDA.

## Rejected alternatives

- **In-process cdylib/P/Invoke into the shell:** rejected — native/audio faults would kill
  the product shell; inconsistent with the existing worker isolation philosophy.
- **C# talks to the Python RVC worker directly:** rejected — duplicates lifecycle ownership,
  bypasses the realtime engine's fail-closed discipline, and creates two control planes.
- **Audio over the control channel (stdin/stdout PCM):** rejected — unbounded buffering,
  no realtime discipline; audio remains in shared memory inside the native layer.

## Validation constraints in this environment

- Capture endpoints blocked (`E_ACCESSDENIED`): end-to-end device tests deferred to
  interactive hardware validation. Synthetic pump harness covers the production code path.
- Virtual-cable routing cannot be installed/validated here; document user-level steps.
