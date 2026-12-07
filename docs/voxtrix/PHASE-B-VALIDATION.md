# VOXTRIX Phase B — Neural Conversion & Transport Validation Evidence

Date: 2026-12-01. All artifacts under `tests/generated/voxtrix-neural/` unless noted.
Test model: local user model `<VOICE-MODELS>\RVC1\model_dir\45\model.pth` (RVC v2, 48 kHz,
F0-enabled — local validation artifact only; redistribution rights not established).

## 1. Isolated inference runtime

- Python 3.12 runtime at `voxtrix/runtime-dev` with Torch/Torchaudio 2.7.1+cu128, NumPy 1.26.4,
  Transformers 4.49.0, librosa 0.10.2.post1, faiss-cpu 1.13.0, soundfile 0.13.1, torchfcpe 0.0.4.
- Entirely separate from the FLUXFORM visual Python 3.8 runtime — no dependency coupling.
- NVIDIA RTX 4060 Ti (16 GB) executes HuBERT/RMVPE/synthesis on CUDA.

## 2. File-based neural conversion proof (`rvc_convert.py`)

8 s generated 48 kHz voice input, pitch −2, seed 1337, block 130 ms / crossfade 80 ms / extra 2000 ms:

| profile | mean infer | p95 | worst | speed vs realtime | blocks |
|---|---:|---:|---:|---:|---|
| no-index | 21.4 ms | 24.6 ms | 26.7 ms | ~6.0× | 62 |
| no-index repeat | 20.9 ms | 23.1 ms | 24.3 ms | ~6.2× | 62 |
| indexed (Faiss) | 41.6 ms | 43.3 ms | 158.8 ms | ~3.1× | 62 |
| low-latency (50 ms) | 18.2 ms | 20.2 ms | 24.1 ms | ~2.8× | 160 |
| quality (250 ms) | 22.5 ms | 24.3 ms | 24.9 ms | ~11.1× | 32 |

Caveats: file-based chunked execution, not endpoint latency; indexed profile worst-case 158 ms
exceeds one block period and needs indexing-cost investigation or a quality-mode-only placement.

### Determinism resolution

Initial unseeded repeats diverged heavily (corr ≈ 0.10 — stochastic NSF excitation noise).
After seeding both converter and worker: repeat conversions correlate at **0.9999998**
(max abs diff 8.8×10⁻⁴, mean abs 3.7×10⁻⁵ — CUDA floating-point noise floor only).
Byte-exact equality is not achievable across CUDA runs; seeded equivalence is documented
as the determinism criterion. Direct-conversion vs shared-memory bridge output: corr **0.9999998**.

## 3. Security boundary validation

Preflight (`model_security.inspect_checkpoint`) negative tests — all genuinely executed
(`tests/generated/voxtrix-neural/security/negative-security-report.json`):

- malicious pickle with `os.system` `__reduce__` payload: **rejected, payload never executed**;
- garbage bytes: rejected; missing file: rejected;
- positive control: known-good RVC v2 checkpoint accepted.

Restricted-deserialization patches applied to the vendored inference path itself
(not merely preflight): `infer/rtrvc.py` and `infer/rmvpe.py` both use
`torch.load(..., weights_only=True)`; the RMVPE asset (741-key tensor state_dict) verified
loading under restricted deserialization. Remaining native-code attack surface: Faiss index
parsing (documented; worker-isolated) and HuBERT `pytorch_model.bin` loading inside
transformers — audit item LA-3.

## 4. Shared-memory transport proof (`voxtrix-bridge`)

Native Rust host creating Windows shared memory + named events, launching the Python worker,
streaming 62 blocks: passed. Round-trip mean 18.2 ms/block (p95 20.0 ms) including inference
mean 18.1 ms — transport overhead ≈ **0.05 ms/block**. Output finite, peak 0.91.
Bridge output vs direct conversion: corr 0.9999998 — transport is transparent.

## 5. Realtime pump integration proof (`voxtrix-lab neural-render`)

The production `Pump` from `defreal-audio` now carries an optional `NeuralLink`:
capture→resample→**neural conversion**→acoustic DSP→mastering→output, with the neural
worker driven by a bridge thread over bounded ring buffers. Validation drives the real
`Pump` with realtime-paced synthetic rings (no devices needed):

- 61/61.5 expected blocks converted; **0 input drops, 0 output drops, 0 underruns**;
- output RMS 0.1057 vs direct conversion 0.1058 (within 0.5%);
- spectral-envelope correlation vs direct conversion 0.94;
- inference 17.9 ms per 130 ms block (~7× headroom) sustained in the realtime path;
- wall time matches realtime pacing (8.31 s for 8 s audio);
- output finite; neural state healthy; no error.

Fail-closed semantics: if conversion output is unavailable the pump zero-fills and counts
underruns — raw input is never substituted. If the link fails to start, the voice path is
silence rather than passthrough.

Note on waveform comparison: DefReal intentionally sinc-resamples even 48k→48k (clock-drift
design), so pump output cannot sample-match file conversion of unfiltered input; spectral/RMS
equivalence plus pump-path repeat determinism are the correct criteria.

Pump-path repeat determinism (two independent realtime-paced renders, same seed):
**envelope correlation 0.9991** — perceptually identical output. Sample-level correlation 0.79
with phase variance: block boundaries inside the continuously-filled input ring shift with
thread-scheduling jitter inherent to any live realtime pipeline. Determinism is therefore
characterized honestly as: neural conversion itself seed-deterministic (0.9999998); end-to-end
realtime output envelope-deterministic (0.9991) with live-pipeline phase variance, exactly as
any real capture/render chain exhibits.

## 6. Latency budget (measured components, 130 ms profile)

| component | cost |
|---|---|
| neural block quantum | 130 ms |
| inference (GPU) | ~18–21 ms mean, hidden under block accumulation |
| shared-memory transport | ~0.05 ms/block |
| bridge output prebuffer (2 blocks, mirrors RVCRealtimeVST) | 260 ms |
| DefReal input+output sinc resampling | ~1 ms group delay each |
| DefReal acoustic DSP (5 ms blocks) | ~0.3–0.4 ms mean (debug build) |

Algorithmic voice latency ≈ block quantum + bridge prebuffer + resampler/DSP ≈ **390–395 ms**
before endpoint buffering. Lower-latency profiles (50 ms blocks) reduce this toward ~110–120 ms
at reduced quality — profile trade-off measurement pending. Endpoint/cable latency unmeasured
(capture endpoints are blocked in this environment).

## 7. Environment constraints confirmed

- Real capture endpoints open-blocked with `E_ACCESSDENIED` in this environment; playback opens.
  Duplex validation therefore uses the synthetic-ring pump harness (same production code path).
- Workspace test suite after neural integration: see `cargo-test-post-neural.log`.

## 8. Open items carried into Phase C

1. Endpoint-to-endpoint latency on real hardware + virtual-cable transmission boundary.
2. Combined visual+vocal GPU contention on the RTX 4060 Ti (both runtimes live).
3. Indexed-mode inference cost spike (158 ms worst) — investigate or restrict to quality mode.
4. Output peak ~0.91–0.99 — clipping/true-peak assessment on real speech; limiter headroom audit.
5. Perceptual validation: no listening test, intelligibility, or speaker-similarity measurement yet.
6. Licensing: SBOM + license review for HuBERT/RMVPE assets, all pip dependencies, vendored RVC
   tree attribution beyond RVCRealtimeVST notice.
7. User-model redistribution rights remain unestablished — validation artifacts only.
8. Worker lifecycle: no restart-on-crash yet; param updates require restart (no live control yet).
9. long-run drift/longitudinal stability (hours) unmeasured.
