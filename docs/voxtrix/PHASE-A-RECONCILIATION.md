# VOXTRIX Phase A — state reconciliation and reconnaissance

Date: 2026-12-01  
Workspace: `<FLUXFORM-ROOT>`

## 1. Authoritative project locations

| Component | Authoritative local state | Use |
|---|---|---|
| FLUXFORM | `<FLUXFORM-ROOT>`; not git-managed | primary writable implementation |
| DefReal | `<PRIVATE-PROJECTS>\DEFREAL`; git main at local `aea2f1d`, one commit ahead of public `5e51ec5`, with substantial uncommitted SONITRIX/OPUSCOPE work | read-only engineering source |
| Official RVC source | local old checkout `<VOICE-MODELS>\RVC-WebUI` at `5524451`; upstream pinned reference clone at `81eed5e8f68b6bed1789f682fe78cdd324495afc` | read-only reference |
| w-okada source | local old checkout at `465ab1f`; upstream pinned reference `7e2ce5c4800010bbc7604968bd29b802534fac05` | read-only reference |
| RVC packaged installs | `<VOICE-MODELS>\RVC1`, `RVC2`; Electron/native-client packages, not clean source trees | runtime behavior reference/model inventory only |

`<PRIVATE-PROJECTS>\FLUXFORM` is only a small manifest/preflight snapshot. `<PRIVATE-PROJECTS>\FLUXFORM_app` is an older November 29 application snapshot. The Desktop FLUXFORM tree is newer and contains the active implementation.

## 2. Recoverable baseline

Created before VOXTRIX implementation changes:

`recovery\voxtrix-pre-20261201T162116324135Z`

The checkpoint contains 71 source/configuration files (about 3.5 MB), including `src`, `engine`, `packaging`, `profiles`, `settings`, `faces`, build scripts and test source. It intentionally excludes `dist`, runtime/vendor symlink payloads, generated test evidence, and large model assets. Its manifest is `baseline-manifest.json` inside the checkpoint.

Recovery procedure: stop FLUXFORM and Python workers, copy the checkpointed source/config files back over the workspace, rebuild with `powershell -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1`, and rerun validation. This tree is not git-managed; do not use git reset/checkout as a recovery mechanism.

## 3. Actual hardware and environment

- Windows 11 Home Insider Preview build 26340.
- Intel Core i7-13700F, 16 cores / 24 logical processors.
- 32 GiB system memory.
- NVIDIA GeForce RTX 4060 Ti, 16,380 MiB VRAM, driver 621.47.
- FLUXFORM portable runtime: Python 3.8.20, Torch 2.0.1+cu118, NumPy 1.22.0; torchaudio, librosa, faiss, soundfile and sounddevice absent.
- System Python 3.15 is not a valid FLUXFORM inference runtime and lacks Torch.
- Python 3.12 exists but has no Torch installation.
- Old RVC virtualenvs are broken because their base Miniconda interpreter is missing.

DefReal documentation and prior validation agree that this environment blocks real capture endpoints with Windows `E_ACCESSDENIED`; playback endpoints open. This is an environment gate, not automatically a product defect.

## 4. IDENTITY ASCENSION reconciliation

Current evidence indicates IDENTITY ASCENSION was implemented after checkpoint `recovery\identity-ascension-pre-20261201-104320` in these files:

- `src/Identity.cs` — strict schema v1 FLUX//IDENTITY document, stable GUIDs, portable references, preview references, import/export, embedded asset protections, compatibility metadata, missing-asset reporting.
- `src/IdentityWorkspace.cs` — identity gallery, save/update/apply/rename/relink/duplicate/delete/import/export, preview capture, measurement during switching.
- `src/Onboarding.cs` — FIRST TRANSFORMATION wizard, including environment/camera/appearance/transformation/identity/virtual-camera steps.
- `src/Portal.cs`, `src/Studio.cs`, `src/Validation.cs`, `src/Preferences.cs`, `src/Portable.cs`, `src/WorkspaceSurfaces.cs` — integration and validation hooks.

Independent compile through `Build.ps1` passed and produced `tests\generated\voxtrix-baseline-build\FLUXFORM.exe` (509,952 bytes). Existing generated evidence shows `identity-post-test.json`, `identity-heartlink-test.json` and `identity-heartlink-test-v2.json` passed; v2 includes identity preview capture, makeup-only identity switch, configuration identity switch, occlusion blackout, disconnect/recovery and worker-termination blackout. Real visual-audit captures exist for the Identities workspace and other major workspaces.

Classification:

- Complete and replay-verified: schema v1 persistence, strict validation, gallery operations, preview capture, makeup-aware switching and blackout invariants.
- Implemented but requiring broader validation: interactive onboarding usability/accessibility, real-camera switching, portable relocation, migration breadth and long-term persistence.
- Outstanding/pre-existing: physical camera access environment gate, OBS receiving-side validation, prior alpha/beta instabilities and the COMMERCIALIX visual-model licensing gate.
- Not present before VOXTRIX: audio scopes, voice references, acoustic/mastering presets, voice previews or FIRST RESONANCE.

## 5. Baseline validation in this pass

- Build: PASS.
- Shared-memory protocol verifier: PASS, 29/29.
- COSMETRIX direct renderer regression: PASS.
- Registry/ROI attempts with system Python 3.15 failed because that interpreter lacks Torch. That is a harness/runtime mismatch; final evidence must use the portable runtime Python.

## 6. DefReal/SONITRIX/OPUSCOPE inventory

The authoritative DefReal implementation is ahead of the public repository; extraction must use the local working tree, not only public `origin/main`.

Source-repository validation before extraction: `cargo test --workspace --locked --offline` passed 128 tests (96 DSP, 25 synthetic pipeline, 7 audio/codec/calibration).

Feature inventory:

- Native audio: CPAL endpoints, duplex engine, mono fold, 48 kHz internal rate, rubato resampling, clock-drift correction, bounded rings, independent Direct Monitor, telemetry and offline rendering.
- DefReal acoustic chain: input gain, MICPRINT, HUMANIZE, PROXIMITY, ROOMSPACE, AMBIENCE, output gain, safety limiter, REALISM macro and deterministic seeded natural motion.
- Scene/environment: ROOMLOGIC propagation, SOUNDSTAGE emitters, door/room attenuation and DefDog synthesis/control/routing.
- SONITRIX: six-band minimum-phase EQ, linked soft-knee compression, frequency-selective de-esser, trim/makeup gain, Preserve/Balance/Resilient profiles and program peak protection.
- OPUSCOPE: bounded libopus local codec preview, bitrate/channel modes, RAW/BASELINE/MASTERED/REMOTE/DELTA monitoring, FFT comparison and transmission PCM isolation.
- Calibration/AUTO-TUNE: guided/file analysis, loudness/true-peak/dynamics/band-energy measurements, matched comparisons and preset persistence.
- SIGNALTRUTH/tap capture: boundary measurements, diagnostic export and explicit five-second local WAV tap with metadata.
- Presets: schema v2 and factory presets Natural Presence, Casual Headset, Lived-In Room, Warm Broadcast and Across the Room.

Inherited validation gaps: real capture is blocked here, sustained virtual-cable loopback previously hit `STATUS_INVALID_HANDLE`, four-hour live soak and remote Discord fidelity are unverified.

## 7. RVC reconnaissance

Pinned upstream revision: `81eed5e8f68b6bed1789f682fe78cdd324495afc`.

- Current RVC targets Python 3.12 and Torch/Torchaudio 2.7.1+cu128.
- It uses Transformers HuBERT/ContentVec, RMVPE/FCPE/PM pitch extraction, v1/v2 synthesizers, optional Faiss indexes and CUDA Graph helpers.
- The official realtime GUI performs conversion inside the audio callback; that threading model is rejected.
- RVCRealtimeVST supplies the correct reference separation: audio-side lock-free rings, a separate Python worker, Windows shared memory/events, bounded request/response sequencing, prewarm, explicit status, inference timing and drop counters.
- Official model loading uses unrestricted `torch.load` in key paths. VOXTRIX must not expose unsafe pickle fallback for imported models.
- w-okada provides a useful modular embedder/inferencer/pitch-extractor reference; its complete server/GUI shell is not required.

Local model inventory exists under `<VOICE-MODELS>\RVC1\model_dir`, including v2 PyTorch models and indexes. Many have unknown or non-redistributable provenance. They may support owner-authorized local compatibility testing only; none are cleared for distribution.

## 8. Licensing findings so far

- RVC upstream source and RVCRealtimeVST: MIT.
- w-okada source: MIT with additional component notices.
- DefReal workspace metadata: MIT OR Apache-2.0.
- libopus 1.6.1 binary: BSD-style license; pinned DLL SHA-256 `278e2dd25a2793d306204c9d966fe0dee6b4f56659b1ea7b759897e406980d79`.
- Existing FLUXFORM visual model weights remain commercially/provenance blocked according to COMMERCIALIX.
- Voice model weights and HuBERT/RMVPE assets require asset-level review. No third-party voice model is cleared for distribution.

## 9. Initial extraction and RESONANCE LAB evidence

Created `voxtrix/native` as a new Rust workspace. Extracted only `defreal-dsp`, `defreal-audio` and the pinned libopus binary/license/provenance required by OPUSCOPE. Excluded the Tauri shell, React UI, installer, website, development assets, target directory and unrelated application infrastructure.

Extraction metadata: `voxtrix/native/DEFREAL_EXTRACTION.json`  
Extracted source fingerprint: `e2a0766b8b9155bd9f5836a2ee086c59a261e7baf71f1debcf807a5fc935dcdc`

Initial results:

- Workspace `cargo check`: PASS.
- Debug lab bench: PASS. Default chain, 2,000 5 ms blocks: mean about 315 µs, p95 about 390 µs, p99 about 628 µs, finite output, p95 real-time factor about 12.8×. This is a debug harness measurement, not the release benchmark.
- Offline direct render: PASS. 44.1 kHz test WAV -> internal processing -> 48 kHz stereo WAV plus loudness-matched A/B files without a virtual cable.
- Audio crate retest with pinned `DEFREAL_OPUS_DLL`: PASS, 7/7, including OPUSCOPE codec and calibration tests.

`voxtrix/worker/rvc_worker.py` is extracted from the MIT-licensed RVCRealtimeVST worker reference. `voxtrix/worker/model_security.py` adds the restricted checkpoint/index preflight boundary. Production inference still requires a vendored RVC loader that performs restricted deserialization directly rather than preflight followed by unrestricted loading.

## 10. Immediate blockers and next steps

1. Build a trimmed pinned RVC inference runtime; existing local Python environments are insufficient or broken.
2. Vendor/adapt the minimal RVC inference modules and patch checkpoint loading to restricted deserialization.
3. Implement native-worker shared-memory transport and deterministic file-based inference tests.
4. Probe devices and document capture blockage exactly; do not claim live-device success here.
5. Measure simultaneous visual+vocal GPU behavior only after a working neural path exists.
