# VOXTRIX ADR-001 — core audio architecture

Status: accepted for RESONANCE LAB qualification, not yet production-qualified  
Date: 2026-12-01

## Decision

Use a **native Rust real-time audio core** extracted from DefReal, with a **separate Python neural inference worker** for RVC. The audio callback performs only capture, playback, bounded ring-buffer movement, resampling state already owned by the audio engine, and deterministic DSP. Neural inference never runs in an audio callback.

The intended processing ownership is:

- FLUXFORM C# shell: product UI, identity orchestration, settings, lifecycle presentation.
- Rust audio core: endpoint capture/render, CPAL/WASAPI behavior, bounded queues, 48 kHz internal transport, DefReal acoustic DSP, SONITRIX mastering, OPUSCOPE observation.
- Python RVC worker: HuBERT/ContentVec features, F0 extraction, retrieval, neural synthesis, model validation/loading/unloading.
- Windows shared memory plus events or an equivalently bounded local IPC mechanism: block transport between native audio and neural inference. This follows the upstream RVCRealtimeVST architecture rather than putting inference in the realtime callback.

## Evidence

1. Official RVC realtime GUI performs inference directly inside a PortAudio callback. That is unsuitable for the product requirement because neural inference can block unpredictably.
2. RVCRealtimeVST at upstream RVC revision `81eed5e8f68b6bed1789f682fe78cdd324495afc` uses a C++ audio-side bridge, lock-free rings, Windows shared memory/events, and a separate Python inference process. That architecture directly matches the required callback discipline.
3. DefReal already implements a native Rust separation: CPAL callbacks only push/pull ring buffers while a pump thread performs resampling and DSP. Its current authoritative local tree passes 96 DSP tests, 25 pipeline tests, and 7 audio unit tests in the source repository.
4. FLUXFORM's visual runtime is Python 3.8 + Torch 2.0.1 cu118 and lacks torchaudio/faiss/librosa/soundfile. Current upstream RVC targets Python 3.12 + Torch/Torchaudio 2.7.1 cu128. Reusing the visual Python environment would create dependency conflict and security coupling; therefore a separately managed inference runtime is justified.
5. The first extracted native workspace in FLUXFORM compiles independently. RESONANCE LAB offline rendering demonstrates direct file PCM -> DefReal DSP -> WAV/A-B output without virtual cables.

## Consequences

- The base FLUXFORM application can remain usable without the optional audio runtime.
- A worker crash can be contained without crashing native audio or the visual engine.
- GPU memory is duplicated to some degree because visual and vocal inference are separate processes; this must be measured.
- The native audio engine must expose explicit lifecycle, health, bounded queue occupancy, underrun/overrun, and fail-closed control interfaces.
- The Python worker must be treated as an untrusted-model parsing boundary. The production vendored inference loader must use restricted deserialization directly, not merely preflight followed by unrestricted loading.

## Rejected alternatives

- **Inference inside CPAL/sounddevice callbacks:** rejected; unpredictable blocking and allocations violate realtime discipline.
- **Embedding RVC in the existing FLUXFORM visual Python worker:** rejected for dependency, lifetime, fault-isolation, memory ownership, and security reasons.
- **Adopting the VST plugin as the product audio engine:** rejected; VST host integration is unnecessary for FLUXFORM. Its IPC architecture is reusable, not its plugin wrapper.
- **Routing RVC through virtual cables into DefReal:** rejected as the internal product path. External virtual cable output remains necessary only at the final transmission boundary.
- **Rewriting DefReal DSP in Python:** rejected; the Rust implementation is tested, deterministic, and substantially cheaper than Python audio processing.

## Measurement status (updated 2026-12-01, see PHASE-B-VALIDATION.md)

- ~~RVC worker inference time by block/context/profile~~ — measured: 18–42 ms mean per
  130 ms block depending on profile (~3–11× realtime headroom) on the RTX 4060 Ti.
- ~~Shared-memory transport overhead and underrun behavior~~ — measured: ≈0.05 ms/block
  transport overhead; zero drops/underruns in the realtime-paced pump harness.
- Native endpoint capture latency and recovery on the real desktop — still open
  (capture endpoints blocked in this environment).
- Concurrent visual+RVC GPU contention, memory use, and frame-time impact — still open.
- Long-run drift between independent audio endpoints — still open.

Integration consequence now validated: the production `Pump` carries the neural conversion
stage ahead of the acoustic DSP chain exactly as this ADR prescribed; fail-closed silence
semantics verified in `voxtrix-lab neural-render`.
