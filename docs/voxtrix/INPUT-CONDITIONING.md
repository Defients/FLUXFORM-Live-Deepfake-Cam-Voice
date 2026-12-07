# VOXTRIX input conditioning, monitoring, and sync — implementation notes

Status: implemented and unit-validated. Hardware validation (real capture
endpoints) remains owed — this environment blocks capture with
`E_ACCESSDENIED`, so realtime-path coverage is synthetic-pump based.

## What shipped (2026-12-01)

Four user-facing voice-path capabilities, all live-toggleable through the
host protocol (`set_chain` / `set_monitor` / `sync_click`) and the Voice
workspace UI:

### 1. Neural noise suppression (RNNoise)

- `crates/defreal-audio/src/input_condition.rs` — wrapper over the
  `nnnoiseless` crate (pure-Rust RNNoise port, BSD-licensed).
- Inserted at 48 kHz mono **before neural conversion**: the voice model hears
  a cleaned signal, which matters because RVC reproduces input noise
  faithfully otherwise.
- Operates on 10 ms frames (480 samples), the native RNNoise quantum.
  Input scaling: ±32768 fixed-point convention required by the network;
  the wrapper rescales to/from the engine's ±1.0 float domain.
- Bit-transparent when disabled (toggle: `ChainParams.noise_suppress`).
- Measured behavior (synthetic probes): speech-tone level preserved within
  0.2 dB while stationary noise floor drops 6–14 dB. Suppression is
  nonlinear — moderate noise is suppressed more aggressively in dB terms
  than extreme noise. Tests assert the user-relevant metric (tone survives,
  noise drops), not a fixed dB figure.

### 2. Acoustic echo cancellation (NLMS)

- `crates/defreal-audio/src/aec.rs` — time-domain normalized-LMS adaptive
  filter, 8192 taps (≈171 ms tail coverage at 48 kHz).
- **Reference signal**: the post-chain, post-user-delay main output — the
  signal that physically plays. Because the tap is downstream of the sync
  delay line, the adaptive filter only has to absorb device buffering and
  acoustic path latency, not the user's alignment delay.
- **Primary signal**: microphone input at 48 kHz, applied before noise
  suppression and conversion. Echo of the converted voice would otherwise
  re-enter conversion as a feedback loop.
- Double-talk protection: adaptation freezes when near-end energy dominates
  (crude energy-ratio heuristic), so the user's own voice is not chased by
  the filter.
- Honest operating envelope, surfaced in the UI tooltip:
  - only useful when output/monitor audio is audible to the microphone;
    headphones or pure virtual-cable routing produce no echo to cancel
  - linear echo only — speaker nonlinearities unmodelled
  - echo path latency beyond the 171 ms tail (e.g. very large sync delays
    through slow output paths) is not covered
- Unit test `cancels_delayed_attenuated_echo`: planted 40 ms / −6 dB echo,
  residual after convergence is less than half the pre-convergence residual
  (test measures convergence, not a fixed ERLE figure — honest for a
  time-domain NLMS with a simple guard).
- CPU cost estimate: ~800 MFLOPs/s mono at 48 kHz in the pump thread —
  a few percent of one modern core, acceptable and toggleable.

### 3. Output alignment delay (voice/video sync)

- `crates/defreal-audio/src/syncdelay.rs` — linear-interpolated fractional
  delay line, 0–2000 ms, click-free parameter smoothing.
- Applies to the **main output branch only** — the monitor branch stays
  immediate, so the user hears themselves without the added latency.
- `ChainParams.output_delay_ms`, live-adjustable; telemetry reports the
  smoothed actual value.
- Sync-test click train: `sync_click` command injects one sharp burst per
  second into the main output upstream of the delay line, so the user can
  compare the click rhythm against the video at the receiver end. Realtime
  mode only.
- True automatic lip-sync across process boundaries (OBS/Discord capture
  pipelines) is not measurable from inside this process — the feature is
  manual alignment with measurement aids (clap test / click train), and the
  UI says exactly that.

### 4. Monitor branch (hear yourself) — pre-existing, now surfaced

- `MonitorConfig { enabled, device, gain_db, muted }` existed in the engine;
  the host now exposes `set_monitor` and the Voice workspace exposes
  device selection, gain (−40…0 dB), and enable.
- Realtime mode only (the synthetic driver has no second output endpoint).

## Device selection

- `list_devices` host command enumerates capture/render endpoints
  (discovery-only — works even where capture is access-denied).
- `start` accepts `input_device` / `output_device` names; the engine
  resolves them via `device::find_input` / `find_output` with `name` or
  `name#n` disambiguation. Empty selection = system default.
- The Voice workspace queries asynchronously at surface draw and on
  "Discover" click; selections persist in preferences.

## Quality / latency geometry

Configure-time (restart-required) parameters surfaced in the UI with three
presets:

| preset      | block_ms | crossfade_ms | extra_ms | latency_blocks |
|-------------|----------|--------------|----------|----------------|
| Low latency | 60       | 40           | 250      | 1              |
| Balanced    | 130      | 80           | 1000     | 2              |
| High quality| 170      | 100          | 2750     | 2              |

Telemetry reports the estimated end-to-end voice latency
(`prebuffer + block + inference + alignment delay`), which is the honest
lower bound before any video-side pipeline delay.

## Validation status

- `cargo test --workspace`: noise-suppression, delay-line, click-train, and
  AEC unit tests pass; pre-existing DSP/pipeline suites green.
- Worker restart-on-crash supervisor in `voxtrix-neural` (`link.rs`):
  the bridge thread respawns a crashed worker, reloads the model, and
  resumes conversion; `worker_restarts` is telemetry-visible.
- End-to-end `--voice-test` harness results: see PHASE-C-CONTROLPLANE.md.
- **Not validated**: real capture endpoints (environment-blocked),
  ERLE measurement on real speaker/mic paths, long-run AEC stability with
  clock drift between unrelated input/output devices. The reference and
  primary share the engine's internal 48 kHz timeline, but unrelated
  hardware clocks drift apart — the resamplers absorb drift, and the
  adaptive filter re-tracks continuously, which is the standard NLMS
  behavior in practice; measurement on real hardware is still owed.

## Integration validation addendum (2026-12-01, second pass)

- Full cargo workspace green after all wiring: 19/19 audio (incl. AEC
  convergence, NS tone/noise probes, delay-line, click-train), 25/25 pipeline,
  96/96 DSP.
- `voxtrix-host` release binary builds clean; protocol probe confirms
  configure/start/set_chain acks and clean shutdown (exit 0).
- `FLUXFORM.exe --voice-test` end-to-end in the product shell: surface render,
  handshake, synthetic conversion (33 blocks at ~22.6 ms inference per 130 ms
  block), live retune without interruption, clean stop — **passed**, including
  from inside the rebuilt portable tree.
- Neural-render regression (realtime-paced Pump through the conversion path):
  output finite, RMS 0.109 vs 0.106 pre-change baseline (within envelope
  variance documented in PHASE-B), no underrun anomalies.
- Two real bugs found and fixed by validation, not by inspection:
  1. Host-process race: the new asynchronous device query could dispose or
     recreate the host while conversion control used it ("No process is
     associated"). All host access is now serialized through a lock; the
     client's command correlation is documented single-flight-per-name.
  2. Voice path resolution: `AppDomain.BaseDirectory` carries a trailing
     separator; `GetParent` on that form costs one ascent level, so the
     five-deep portable candidate layout (`artifacts/candidates/<stamp>/…`)
     fell one level short of the repo root. Walk normalized and deepened.
- Camera discovery in the rebuilt portable tree (`portable-win64-20261201T205443Z`):
  Brio 1080p + EMEET SmartCam S600 physical, Snap Camera/OBS/virtual endpoints,
  both msmf and dshow backends, zero backend errors.

## Packaging status

The portable tree remains video-complete and voice-functional **on machines
where the development tree is reachable** (parent-walk resolution). Bundling
the voice runtime (unpruned dev runtime ≈ 6.7 GB + worker/core ≈ 0.4 GB)
into the portable layout is a distinct packaging work item requiring a
pruned inference-only runtime; documented in PHASE-C-CONTROLPLANE.md.
