# CHRONOTRIX development runbook

Render Studio uses the native FLUXFORM shell and a separate 64-bit CPython 3.12 media worker. The optional worker stays dormant on launch and when using Live Studio. The media worker performs the source-clock round trip, and Transform additionally launches the audited local visual runtime through a bounded one-frame pipe. These commands stage and use an isolated development build on the same Windows machine.

## Build and launch

Run in PowerShell from the FLUXFORM workspace root. Set `$mediaPython` to an installed CPython 3.12 x64 executable with pip. The existing local `voxtrix/runtime-dev/Scripts/python.exe` was used as an interpreter for the development run. All CHRONOTRIX dependencies install to a separate target directory.

```powershell
$root = (Get-Location).Path
$mediaPython = Join-Path $root 'voxtrix/runtime-dev/Scripts/python.exe'
$dev = Join-Path $root 'artifacts/chronotrix/queue-quality-build'
$evidence = Join-Path $root 'tests/generated/chronotrix'
$env:FLUXFORM_CHRONOTRIX_ROOT = Join-Path $root 'chronotrix'
$env:FLUXFORM_CHRONOTRIX_PYTHON = $mediaPython
$env:FLUXFORM_CHRONOTRIX_DEV_DEPS = Join-Path $root 'artifacts/chronotrix/dev-deps'
$env:FLUXFORM_CHRONOTRIX_VISUAL_ROOT = $root
& $mediaPython -m pip install --only-binary=:all: --require-hashes --target $env:FLUXFORM_CHRONOTRIX_DEV_DEPS -r chronotrix/requirements.txt
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Build.ps1 -Destination $dev -AcquisitionDestination (Join-Path $dev 'build-tools')
& $mediaPython -I -B chronotrix/worker.py hello
& (Join-Path $dev 'FLUXFORM.exe')
```

Open **Render Studio** with `Ctrl+4`. Import or drop a local clip, choose a video stream and an audio stream when several are available, then queue a new MP4 filename. Select the job and use **Run / resume**. The initial Restore profile applies a small bounded detail correction. Transform requires an authorized saved Identity and compatible local SimSwap dependencies. The development Transform + Hyper-Realistic chain combines both stages with Transform applied last. Use **Compare** for the matched-frame wipe and to check each Transform frame’s subject decision. **Clear cache** removes temporary frames from completed or canceled jobs while retaining metadata and the export. Reveal opens the containing folder.

Use **Import another** to queue a second clip while the first renders. Render Studio preselects the source’s default audio track when it can be copied to MP4, or the first compatible track. Review or change it in **Audio stream**. Export filenames get a numeric suffix when a previous file or outstanding job already uses the suggested name. Select each queued job and run it when ready.

Choose **Max quality** for a slower, lower-compression H.264 export. With **Restore** it also applies edge-aware luma cleanup to retain detail without sharpening strong edges. With **Transform** it uses the selected Identity and the same verified replacement and tracking path, then applies the higher-quality encode. The profile stays source-sized through 1080p SDR. Photorealistic neural restoration still requires model selection and live-action visual evaluation. [FFmpeg codec documentation](https://ffmpeg.org/ffmpeg-codecs.html#libx264_002c-libx264rgb)

## Hyper-Realistic Restyle (development)

**Hyper-Realistic Restyle** is an optional local-first generative workflow rather than the conservative Restore filter. The default backend is Wan2.1 VACE 1.3B (`Wan-AI/Wan2.1-VACE-1.3B-diffusers`, pinned revision `ec4d2cb062b548996b179d493fdd05340de702a1`, Apache-2.0) running locally through diffusers. It is a video-to-video control path intended for visibly transforming CG/stylized/degraded input toward photorealistic footage while using grayscale or optional depth control to preserve motion and layout. The depth-control annotator is `depth-anything/Depth-Anything-V2-Small-hf`, pinned revision `5426e4f0f36572d16453bbda7a8389317b1bef99`, Apache-2.0. The models are user-acquired, are not application artifacts, and require roughly 19 GB of user-local disk plus a CUDA PyTorch development runtime.

The development overlay used here pins `diffusers==0.39.0`, `transformers==4.57.6`, `accelerate==1.10.1`, `huggingface-hub==0.36.2`, `opencv-python-headless==4.12.0.88` and `fal-client==1.0.3` in `artifacts/chronotrix/dev-deps`. It relies on the existing CUDA torch 2.7.1+cu128 development interpreter; do not copy torch or the models into release artifacts. Install the direct overlay packages for local development with:

```powershell
& $mediaPython -m pip install --target $env:FLUXFORM_CHRONOTRIX_DEV_DEPS diffusers==0.39.0 transformers==4.57.6 accelerate==1.10.1 huggingface-hub==0.36.2 opencv-python-headless==4.12.0.88 fal-client==1.0.3
```

After the base media packages and overlay are installed, acquire the models explicitly:

```powershell
& $mediaPython -I -B $worker acquire-restyle
```

Render Studio reads the worker's capability report and disables queueing when the runtime, model files, CUDA device, or optional depth model is missing. Restyle settings include backend, control mode, transformation strength, source adherence, seed, inference steps, guidance, positive/negative prompts, a realism reference image, and restore-before-restyle. The reference is resolved at immutable job creation in this order: a content-matched sidecar such as `<video-stem>-first-frame.png` beside the source (`.jpg`, `.jpeg` and `.webp` variants also match), then a user default at `settings/restyle-realism-reference.png` (or the other documented `restyle-first-frame-anchor` / `restyle-reference` stems), then — the normal case — automatic generation of a content-matched photoreal first-frame anchor. The raw CG source frame is intentionally never used as the anchor because it carries the appearance being removed. Choose **Clear**/pass `--restyle-no-reference` to disable references and generation explicitly, or **Browse…**/`--restyle-reference` for a manual image.

Automatic anchor generation runs once per job, before the first chunk, inside the backend that will render the job: a short bootstrap clip (at most nine leading frames) is rendered with elevated inference steps, and frame zero becomes the realism reference for every chunk. The anchor is stored in the durable job directory for deterministic resume and mirrored beside the source as `<video-stem>-first-frame.png` (never overwriting an existing file), so later jobs of the same video reuse it instead of regenerating. If generation fails, the job logs `anchor_generation_failed`, falls back to the user default or the bundled synthetic AEON portrait, and continues; the failure and the fallback origin are recorded in the job log and final verification (`restyle.auto_anchor`). The cloud backend does not spend an extra cloud operation on a bootstrap: its per-chunk generated-anchor progression already keeps the render self-consistent, and it seeds the sidecar from the first output frame for future runs. Restore-first performs cleanup before control extraction locally; with the cloud backend it submits restoration before restyling. Local generation is memory- and time-intensive on a 16 GB GPU. Close other GPU-heavy applications, expect minutes per short clip, and do not treat this development surface as a shipping runtime package.

The optional `fal-ltx23-render-to-real` backend is never a silent fallback. It requires `FAL_KEY`, per-job upload authorization, and per-job cost authorization. Standard/Max route to different cloud resolution, adapter intensity, detail-refinement, inference-step and encode settings. Cloud processing uploads video and any selected/generated reference images to fal.ai; local Wan VACE processing does not upload them. For cloud chunking, the configured reference anchors only frame zero. Later chunks automatically upload the already generated frame that corresponds to their first context frame as the first-frame anchor; a frame-zero reference is never incorrectly reused as the anchor for a later cutaway/time range.

Every restyle job writes structured inference evidence to `restyle-log.jsonl` inside the durable job directory, including backend, model/revision or endpoint, prompt and negative prompt, conditioning values, control mode, seed, steps, quality profile, input/inference/output resolutions, chunk counts, timing, and memory telemetry. Final verification records the same immutable settings beside the normal media timing/audio evidence.

## Transform + Hyper-Realistic chain (development)

**Transform + Hyper-Realistic** (`--workflow restyle-transform`) is the face-safe combined workflow. Despite the user-facing name, the worker deliberately runs **Restyle first and Transform last**: the generative pass never repaints an already swapped face, while the normal verified replacement, subject tracking, and feathered face compositing still operate on the restyled frame. This favors identity fidelity and clean integration over the uncertain benefit of regenerating the swap itself. The swapped face is therefore only as detailed as the selected authorized Identity and the existing Transform model; use a high-quality Identity source. Frames where the subject cannot verify are restyle-only rather than original-source frames.

The chain accepts the Transform identity snapshot and subject anchors together with every Restyle backend/quality setting. Anchor coordinates are chosen on the original source and are applied in the same image coordinates after Restyle; control settings are expected to preserve layout, but very high-strength generation that moves the subject can invalidate tracking just like a cut. Verification records `workflow_order: ["restyle", "transform"]`, the immutable Restyle evidence, and per-frame subject outcomes. A compressed checkpoint of the last pre-Transform restyle frame is retained only to restore temporal-reference continuity after pause/crash recovery; cache cleanup removes it. Durable final cache frames are post-Transform and are never fed back into Restyle, which also prevents a chained cloud resume from uploading the swapped identity as a generated reference. The current cloud chain cannot reconstruct multi-frame first-frame anchors after interruption, so cloud resume continuity is weaker than uninterrupted output.

This workflow stacks two slow neural pipelines in one job. Local Wan VACE generation is already memory- and time-intensive on a 16 GB GPU. The visual Transform runtime starts lazily when the first restyled frame is ready, then remains resident while later chunks are produced; idle diffusion cache is released before frames are yielded to Transform. Close other GPU-heavy applications, expect substantially longer render times than either workflow alone, and do not treat the chain as a shipping runtime package. The cloud backend still requires the same explicit upload and per-job cost authorization; the Transform stage remains local.

For footage with several people or shots, open **Choose subjects**. Load a source frame and click the face you want to replace, then choose **Add anchor**. The X and Y fields provide a keyboard alternative and use percentages of the source image. Add another anchor on the first clear frame of a new shot or after a subject returns. **Use anchors** saves those choices for the job. Each anchor starts a fresh track. Frames before the first anchor, across a cut, and after lost or ambiguous tracking retain the source until the next anchor. Leave the list empty to use the original single-continuous-subject workflow. An anchor that cannot verify one subject fails the job with its frame number.

The development entry point accepts progressive, even-dimension BT.709 SDR video through 1920 × 1080, including selected muxed MP4/MOV and Matroska/WebM streams. Unspecified SDR color metadata is interpreted as BT.709. The export is source-sized, limited-range BT.709 H.264 MP4 on the source's presentation clock, with an already compatible selected audio stream copied. It preserves original frame spacing including VFR. Existing destinations, rotated display matrices, HDR, anamorphic and changing dimensions and unsupported audio-copy codecs are refused. Source HDR and geometry conversions, trims, overwrite, additional codecs and sample-accurate voice renders need further work.

## Headless and verification commands

```powershell
$worker = Join-Path $root 'chronotrix/worker.py'
$env:PYTHONPATH = $env:FLUXFORM_CHRONOTRIX_DEV_DEPS
& $mediaPython -B tests/verify_chronotrix.py --long --output $evidence
& $mediaPython -B tests/verify_chronotrix_subjects.py --identity-exe (Join-Path $dev 'FLUXFORM.exe') --output (Join-Path $evidence 'temporix')
& $mediaPython -I -B $worker probe $inputClip
& $mediaPython -I -B $worker source-frame $inputClip 0 21
& $mediaPython -I -B $worker create $queueRoot $inputClip $newMp4 --video 0 --audio 1 --workflow restore
& $mediaPython -I -B $worker run $jobDirectory
& $mediaPython -I -B $worker status $jobDirectory
& $mediaPython -I -B $worker pause $jobDirectory
& $mediaPython -I -B $worker cancel $jobDirectory
& $mediaPython -I -B $worker preview $jobDirectory 0
& $mediaPython -I -B $worker cleanup $jobDirectory
```

`create` returns a job ID. Set `$jobDirectory` to that subdirectory of `$queueRoot`. Use the stream indexes returned by `probe`. For Transform, produce a new snapshot with `FLUXFORM.exe --chronotrix-identity <identity-json> <new-snapshot-json>` and pass `--workflow transform --identity-snapshot <new-snapshot-json> --visual-root <development-root>` at job creation. The combined chain uses `--workflow restyle-transform` with those Transform arguments plus the Restyle arguments. The same production Identity parser handles schemas 1–3. For UI evidence use `FLUXFORM.exe --render-test <source-mp4> <new-output-mp4> <new-report-json>` with absolute paths and an isolated `FLUXFORM_IDENTITY_STATE_ROOT`.

Pass `--quality max-quality/1` to `create` for Max quality. The default `refine-dev/1` remains Standard. The queue refresh test accepts `FLUXFORM_CHRONOTRIX_TEST_SECOND_CLIP` with a source whose second audio track is the default and whose basename matches the first source. Name the first export `<basename>-chronotrix.mp4` to exercise unique output naming.

The matched quality baseline uses deterministic synthetic reference/degraded pairs for compression, low light, fast motion, occlusion, and cuts:

```powershell
& $mediaPython -B tests/verify_chronotrix_quality.py --output (Join-Path $evidence 'quality-baseline')
```

It renders Bypass, Standard, and Max quality from identical degraded input, compares pre-encode lossless cache frames with the matched reference, separately measures compression cost in the decoded export, checks cadence/audio/counts, writes contact sheets and `quality-frames.ndjson`, and samples the pinned ArcFace embedding as a synthetic identity-drift proxy. `--skip-identity` produces a faster smoke report without that proxy; `--cases compression,low-light` and `--variants bypass,standard` select subsets. Cache units are cleared after measurement while reports, exports, metadata, and contact sheets remain. The VRAM field is best-effort system-wide `nvidia-smi` telemetry on Windows, not process attribution. The ArcFace proxy is an embedding measurement on synthetic portraits, not human perceptual approval or the G06 reviewer gate.

Pass `--identity-exe <development FLUXFORM.exe>` to add the `post-transform` fixture. The harness first generates a lossless single-subject clip, creates its Identity snapshot with `FLUXFORM_IDENTITY_STATE_ROOT` redirected into the fixture, runs the offline Identity Transform path, requires all 48 frames to transform, uses the resulting pre-encode cache as the pristine already-transformed reference, then compresses/degrades it for the matched Bypass/Standard/Max comparison. This measures restoration of already-transformed footage without conflating restoration with Transform correctness; the transform generation report, executable and snapshot hashes are embedded in the quality report.

The isolated PGTFormer benchmark is test tooling only. It uses exact hash-pinned bytes under `artifacts/chronotrix/pgtformer-benchmark/`, never the production worker or shell. After the owner-approved acquisition and overlay installation, the local-files-only compatibility smoke is:

```powershell
$pgt = Join-Path $root 'artifacts/chronotrix/pgtformer-benchmark'
Push-Location $pgt
& (Join-Path $pgt 'overlay/venv/Scripts/python.exe') -I -B (Join-Path $root 'tests/pgtformer_smoke.py') --benchmark-root $pgt
Pop-Location
```

The six-case synthetic matched-clip benchmark takes several minutes on the RTX 4060 Ti development machine and writes a timestamped evidence directory under `artifacts/chronotrix/pgtformer-benchmark/evidence/matched-clips/`:

```powershell
& $mediaPython -B tests/benchmark_pgtformer_matched.py
```

Useful subsets are `--cases compression post-transform`, `--skip-identity`, and `--batch-size 1`. Batch sizes above one are currently expected to fail because the reviewed upstream temporal ResNet shortcut does not broadcast multiple independent windows correctly. The benchmark uses oracle synthetic face positions, compositing only inside a feathered face rectangle, so it does not qualify detection, tracking, alignment, real footage quality, or production integration. PGTFormer remains non-commercial/weights-lineage blocked; see `chronotrix/PGTFORMER-CANDIDATE.md`.

Append `--subject-anchor 1 .25 .49 --subject-anchor 21 .75 .49` to start the first track on the left and a second on the right starting at source frame 21. Anchor frames and `source-frame` use one-based presentation ordinals. The completed export’s `preview` command takes a zero-based index. You can pin the source preview with `--subject-source-stamp <source_bytes> <source_modified_ns>` from the `source-frame` response. Render Studio pins it automatically. Up to 32 anchors can be stored in the immutable request. Set `FLUXFORM_CHRONOTRIX_TEST_IDENTITY` to an authorized saved test Identity to exercise the native subject picker with `--render-test` and the two-portrait fixture.

### Subject intelligence

An anchor selects one face on its frame. From there the tracker is no longer a one-shot follower:

- **Identity evidence.** At the anchor frame the subject's ArcFace embedding (the same network the swap uses) and a regional colour signature of the aligned crop (hair, eye strip, face) are captured. Both channels must agree for an automatic decision: ArcFace alone cannot tell look-alike stylised characters apart (measured 0.90 between two different cartoon avatars), and colour alone cannot tell a cartoon from a person with the same palette. Thresholds are the `IDENTITY_*` constants in `subjects.py`, calibrated in `tests/generated/subject-logic/`.
- **Adaptive search.** After loss, a cut or ambiguity the worker searches again instead of staying dead. Static content widens the detection gap (1, 2, 4 up to 8 frames); any real frame change returns to every frame, and a candidate on screen is confirmed on the very next frame.
- **Confident only.** A face is re-acquired automatically only after two consecutive confident two-channel matches with no overlapping face. Marginal matches are reported as `review` and are never transformed automatically. With no usable identity evidence the old terminal-loss behaviour applies.
- **Drift repair.** While tracking, a collapse of either channel on consecutive frames means the optical-flow tracker jumped to another face. The track is dropped and the search resumes.
- **Audit.** Verification carries `subject_events` (`reacquired` frames, `drifted` frames, `review_spans`) next to the per-frame `subject_outcomes`, which now include `scanning` and `review`. Render Studio summarises them under the job.
- **Pre-render check.** `worker.py check-subjects <source> <video> --visual-root <root> --subject-anchor F X Y ... [--samples N]` loads only the face detector and ArcFace (not the swap generator), confirms each anchor lands on exactly one face and samples the clip to predict how much of it the subject is confidently visible in. Render Studio exposes it as "Check anchors" in the subject picker.

Jobs from earlier builds that ran the subject tracker (Transform and Restyle+Transform) cannot be resumed after this change, because their committed frames came from different tracking behaviour; other workflows still resume. The live engine does not use this tracker yet.

## Contracts

- Protocol 1 emits JSON lines containing `protocol`, `event` and structured state. `hello` reports runtime versions and hashes. `run` is one process per job and checks a queue-wide scheduler lease plus a job lease. Cooperative pause/cancel messages carry the active attempt ID. Crash recovery derives an interrupted state when active state survives the OS lease. In-app live visual and neural-voice starts request a pause and wait for the active render before starting. Runtime upgrades keep exact predecessor fingerprints for compatible queue recovery; changing Transform or subject-tracking semantics still requires a new job.
- Job schema 1 is a write-once `request.json` whose hash is stored in `state.json`. The request pins source content, streams, the quality profile, runtime source digests and optional avatar/visual model digests and subject anchors. The patched worker accepts the exact immediately preceding Standard runtime snapshot in addition to its own. During recovery the media worker validates cached source timestamps from the beginning. Anchored visual replay starts at the most recent applicable anchor and checks replayed decisions against the cache. Automatic single-subject recovery starts visual replay at frame one.
- Each work unit has up to eight frames and records start index, integer PTS and duration, size and SHA-256. Transform and chained Transform + Hyper-Realistic units also record a subject decision and track ID per frame. An anchored track’s ID equals the source frame where it started. Forward and backward optical flow between adjacent frames must agree with exactly one fresh landmark detection. Overlapping face bounds preserve the source, and the worker confines changes to a feathered face rectangle for a verified anchor. Pixel preservation outside the rectangle applies to pre-encode BGR. H.264 recompression can change decoded pixels. [OpenCV optical flow documentation](https://docs.opencv.org/4.x/d4/dee/tutorial_optical_flow.html)
- Per-frame BGR is lossless zlib inside the development cache. FFmpeg re-encodes across all valid units at finalization. The worker verifies decoded PTS and cadence and compares audio packet payload, timing and boundaries before installing the export. The job caps cache use at 12 GiB by default and maintains a local free-space margin.
- Finalization records intent only after verification and a flush. It publishes beside the destination using a no-replace operation. A failed state write retains the last durable checkpoint or publication intent. On restart a digest-matching export satisfies the intent, avoiding a duplicate. Private queue state contains local references and cache files can contain reconstructed frames. Store it on a local machine and use cache cleanup when the frames are no longer needed.
- For a runtime installed beside the application, the expected development layout is `chronotrix/worker.py`, `media.py`, `transform.py`, `subjects.py` and `runtime/python.exe` with matching packages. Unsetting the overrides and removing that optional directory disables rendering. Queue state and user exports persist independently under the app's settings or selected output location. The development run does not produce a redistributable runtime package.
