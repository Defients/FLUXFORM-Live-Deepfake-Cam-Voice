# FLUX//NULLTRIX III — Computational Topology Map

Status: evidence draft generated during Generation III implementation. Measurements are qualified only where cited; unresolved attribution is stated explicitly.

## 1. Frame execution map

The live visual worker executes the following production sequence for a normal identity-swap frame.

1. **CAMTRIX / FLUXCORE capture**
   - Input: camera frame in host memory.
   - Detection can run in a bounded one-frame-ahead worker. The main thread receives a packet containing the mirrored frame, sequence, capture timestamp and detector results.
   - Representation: host `uint8` BGR image.
   - Ordering: repeated or out-of-order detector packets are rejected.

2. **Detection and alignment**
   - Input: host frame.
   - Output: affine matrices, aligned target crops and full-face landmarks.
   - Execution: MediaPipe/OpenCV host work; detector portion may overlap through FLUXCORE.
   - Temporal state: stabilized matrices and cadence-dependent geometry are retained.
   - Coordinate spaces: original-frame landmarks, aligned-crop coordinates and stabilized affine matrices are distinct and are not interchangeable.

3. **Target-crop preparation**
   - The current frame is warped with the stabilized matrix.
   - Optional pre-swap crease processing mutates the target crop in host memory.
   - The crop is converted from BGR bytes to RGB float CHW tensor and uploaded for inference.

4. **SimSwap**
   - Input/output: CUDA tensor for the normal GPU path.
   - Output remains in `[0,1]` RGB CHW crop representation.
   - Correctness evidence: startup parity reports maximum error zero in the exercised configuration.

5. **Crop refinement and restoration**
   - GPEN crop-native route can follow the legacy host path or the opt-in FLUXRESIDENT CUDA path.
   - Legacy path downloads the swapped crop, performs host byte/color operations, invokes the FaceGAN wrapper and uploads the resulting tensor.
   - FLUXRESIDENT keeps ordinary eligible crops on device, but periodically executes a legacy reference crop as a numerical audit. Audit/reference samples are not steady-state per-frame costs.
   - Mouth, philtrum, lip and OCULATRIX refinement are host operations. `host_mouth_handoff` intentionally keeps a crop on the host across GPEN suffix, landmark operations and related refinement, then performs one upload at the compositor boundary. This is an already existing optimization, not a Generation III change.
   - Coordinate spaces remain stage-specific: original landmarks, crop landmarks, GPEN-resized geometry and refined crop geometry must not be conflated.

6. **Reverse compositing**
   - Input: refined crop tensor, full-frame affine matrix and original frame.
   - Execution: legacy/full/packed CUDA paths or explicit ROI variants depending on configuration and eligibility.
   - Output: host full-frame `uint8` BGR image.
   - The compositor boundary normally includes device-to-host transfer and therefore often becomes the point where previously submitted CUDA work is observed to complete.

7. **HEARTLINK output boundary**
   - `scope.finish()` occurs before `Bridge.offer()` in the production loop.
   - `Bridge.offer()` is synchronous with the processing loop. It executes COSMETRIX/DERMATRIX, validates freshness/session/pixel transformation, computes provenance and publishes or drops the frame.
   - Therefore renderer-inclusive wall throughput is affected by output validation even though the older `processing` span alone did not include it. Generation III measures `offer_render_validation` separately and pools `processing + offer` as render critical path when paired samples exist.

8. **Transport and presentation**
   - Shared-memory publication copies the validated frame into bounded transport slots.
   - PORTAL presentation is downstream and outside the RENDER layer. The benchmark render sink preserves production execution through publication selection while discarding only the output-boundary write/presentation operations selected by the layer.

## 2. CPU/GPU residency map

| Stage | Normal execution | Representation | Important ownership/synchronization |
|---|---|---|---|
| Capture/mirror | CPU | BGR `uint8` frame | immutable packet ownership required |
| Detection | CPU worker | landmarks/matrices | one-frame-ahead overlap; packet ordering enforced |
| Alignment/warp | CPU | BGR `uint8` crop | host memory |
| SimSwap | CUDA | RGB float CHW | async device work |
| Legacy GPEN crop | host boundary + model wrapper | byte crop/float tensor | `.cpu()` download is an explicit synchronization boundary |
| FLUXRESIDENT GPEN | CUDA for eligible steady state | RGB byte/float tensors | host suffix or audits can reintroduce synchronization |
| Mouth/ocular refinement | CPU | BGR byte crop | landmark/model semantics require host execution |
| FLUXDETAIL | tensor device | float CHW | follows the crop tensor's current residency |
| Composite | CUDA when packed/full CUDA path selected | full-frame tensor | output readback synchronizes |
| COSMETRIX/DERMATRIX | CPU | BGR byte frame | ordinary production path inside `offer()` |
| Validation/provenance | CPU | full frame and metadata | Generation III exact probe removes most successful-frame full scans |
| SHM transport | CPU | byte frame + header | bounded publication; no duplicate counting permitted |

## 3. Synchronization boundary inventory

The most important boundaries identified so far are:

1. GPU crop download in the legacy GPEN path.
2. Host suffix interaction when crease, mouth or OCULATRIX processing is active.
3. Single controlled upload after the consolidated host refinement interval.
4. Device-to-host full-frame materialization at compositing.
5. CPU COSMETRIX/DERMATRIX execution in `Bridge.offer()`.
6. Exact pixel-transformation validation in `Bridge.offer()`.
7. Shared-memory publication copy and GUI presentation.

FLUXCORE concurrency overlaps detector work with the previous frame. It does not make the main transformation chain fully parallel. Stage timings must not be summed as independent serial costs because CUDA submission, completion and one-frame-ahead detection overlap.

## 4. Generation III measurement correction

Before correction, the benchmark replaced `Bridge.offer()` with a no-op. Because production `offer()` invokes COSMETRIX, that benchmark unintentionally suppressed cosmetic execution as well as transport. It also loaded current first-party engine code for historical variants.

Corrected behavior:

- TRANSFORM excludes `offer()` entirely.
- RENDER preserves the real `offer()` call and uses a narrow benchmark sink only at output publication.
- Variants stage frozen first-party `engine/` and RC3/vendor overlay state independently.
- Applied settings, acknowledgements and effective values are validated.
- COSMETRIX execution counters, GPEN forward counters, resident/legacy route counters, compositor mode, device readiness and output dimensions are recorded.
- `offer_render_validation` is measured for every production offer call in renderer-inclusive benchmark variants.

## 5. Confirmed synchronization/validation cost

An exact successful-frame validation scan cost approximately 7.08 ms mean in the corrected Gen2 render harness. The scan existed because validation and provenance each performed a full-frame `np.array_equal` comparison. A deterministic sparse negative probe plus single exact fallback/reuse reduced the measured offer boundary to approximately 0.23 ms mean in the matched Gen3 measurement while remaining exact: any off-probe difference still causes a complete exact comparison.

This is a synchronization-independent CPU cost reduction. It does not lower rendering resolution, alter provenance semantics or skip validation.

## 6. Current unresolved attribution questions

- How much observed composite time is blending arithmetic versus completion of previously submitted CUDA work at readback.
- How much host crop cost is necessary MediaPipe/OpenCV computation versus repeated representation conversion.
- How much detector cost is hidden by frame-ahead overlap under sustained load.
- Whether additional
 overlap is possible without increasing end-to-end latency or breaking freshness ordering.
- Active COSMETRIX cost decomposition by effect and mask operation under the corrected render harness.

These questions must remain open until profiler evidence separates originating computation from synchronization boundaries.
