# COMMERCIALIX Benchmarks

Measurements are evidence snapshots, not marketing numbers. Historical results are labelled as such and are not treated as fresh proof.

## Environment and method notes

Fresh COMMERCIALIX replay measurements used the embedded portable runtime, generated replay input, generated avatar artwork, 1280×720 target geometry, CUDA-enabled PyTorch and the existing HEARTLINK validation harness. Results vary with GPU, camera, feature state and transport mode. Physical-camera throughput was not freshly revalidated in this pass.

## Fresh replay baseline — GUI heartlink synthetic/replay path

Artifact: `tests/generated/commercialix-baseline-heartlink-test.json`

- Capture arrivals: approximately 55.05 FPS
- Capture interval rate: approximately 59.65 FPS
- Transformed/processed/sent: approximately 20.53 FPS
- Transport: shared memory
- Worker CPU: approximately 6.16% normalized process CPU
- Worker working set: approximately 1,154 MiB
- GPU utilization telemetry: approximately 60%
- GPU VRAM telemetry: approximately 4,396 MiB
- SHM write mean: approximately 0.344 ms
- SHM drops: 0
- Queue drops: 0
- Last end-to-end latency sample: approximately 108.5 ms
- Clean-window FPS: approximately 20.48 FPS

## Fresh engine-level verify_heartlink sample

Observed in the full validation log for the JPEG-mode verification run:

- Transformed/processed/sent: approximately 17.57 FPS
- Capture distinct: approximately 49.32 FPS
- Processing mean: approximately 51.66 ms
- Detection mean: approximately 11.07 ms
- SimSwap mean: approximately 0.54 ms in the graph-resident path
- GPEN mean: approximately 22.21 ms
- Mouth/midline landmark warp mean: approximately 11.94 ms even with PHILTRIX/LIPTRIX inactive in the sampled neutral profile because OCULAR/mouth handoff logic can still enter the shared host-pixel stage
- Composite mean: approximately 7.69 ms
- JPEG encode mean: approximately 10.30 ms
- Pipe write mean: approximately 0.05 ms
- Transport: JPEG in this run
- GPU utilization: approximately 59%
- VRAM: approximately 4,515 MiB

## Distribution baseline

- Portable tree: 24,878 files, 5,791 MiB / 5.66 GiB uncompressed
- Zip: 3,394 MiB / 3.32 GiB
- Dominant cost: CUDA-enabled PyTorch runtime and associated native libraries

## Stripped candidate measurement — provisional

A hardlink-materialized experimental copy was pruned using evidence-based candidates. After corrections required by validation, it measured approximately 15,962 files / 5,080 MiB (4.96 GiB), about **711 MiB uncompressed smaller** than baseline. This is not yet a final distribution measurement because the copy was experimental and the packaging script must be rebuilt and validated end-to-end.

Validated pruning lessons:

- `torch/testing` is not removable: normal torch initialization reaches `torch.autograd.gradcheck`, which imports it.
- Whole MediaPipe module folders are not removable because package initialization imports calculator/protobuf modules. Heavy unused `.tflite` assets require surgical treatment.
- `dlib`, `face_alignment`, `numba` and `llvmlite` were absent from the stripped candidate when `verify_heartlink` passed after the staged DOT lazy-import fix.
- `scipy` cannot currently be removed because normal `skimage` imports require it.

## Historical context — not fresh proof

Earlier project reports described a matched 720p60 synthetic replay around 30 FPS end-to-end with zero stable-window drops, and older PRISMATIX tables in the roughly 12–18 FPS range depending on configuration. These numbers differ by harness, feature state, transport mode and code revision. They are retained only as context and must not be cited as current COMMERCIALIX results.

## Performance interpretation

The largest measured frame-cost centers are GPEN/restoration, host-pixel facial refinement/midline work, compositing and detection. Transport is not the primary bottleneck when SHM is active. Optimization should therefore focus on avoiding inactive feature work, reducing host/device round trips and assessing restoration resolution/routes. No benchmark-driven quality regression is acceptable.
