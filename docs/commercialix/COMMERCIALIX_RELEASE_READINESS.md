# COMMERCIALIX Release Readiness

## Recommendation

**Do not commercially release or publicly redistribute the current package.**

The application is technically sophisticated and portable, but the current machine-learning model stack is not cleared for commercial redistribution. This is a hard legal/provenance gate. Technical validation cannot override it.

## Gate assessment

| Gate | Status | Evidence |
|---|---|---|
| Licensing/provenance | **FAIL** | SimSwap, ArcFace/InsightFace-style, GPEN and RetinaFace artifacts are restricted or unresolved. See COMMERCIALIX_LICENSE_MATRIX.md. |
| Privacy architecture | PASS with continued obligations | Raw frames are not exposed; fail-closed output and local-first operation are verified by design/replay tests. Responsible-use messaging must remain prominent. |
| Security | CONDITIONAL | Hash-pinned models/sources and bounded repair are strong; dynamic staging and old dependency pins require vulnerability review. |
| Portability | PASS for private Windows/NVIDIA audience | Embedded runtime works without global Python/Conda; Windows x64 + NVIDIA CUDA remains required. |
| Distribution efficiency | FAIL for commercial polish | 5.66 GiB uncompressed / 3.32 GiB zip baseline is too large; provisional pruning reduces this but is not yet release-validated. |
| Automated correctness | CONDITIONAL | Core replay tests pass, but fresh alpha2/beta matrix failures require classification and resolution. |
| Performance | CONDITIONAL | Real transformation is roughly 17–20 FPS in fresh replay measurements, below 60 FPS capture and below ideal commercial expectations for 720p. |
| Productization | CONDITIONAL | UI is polished, but licensing, first-launch rights/consent messaging, hardware expectations and rebuild reproducibility remain incomplete. |

## Required before any commercial/public release

1. Replace or separately license all restricted model weights and restricted model-adjacent code.
2. Counsel review of CUDA/cuDNN redistribution notices, MediaPipe model cards, training-data downstream restrictions and the outbound project license.
3. Produce a clean-room rebuild from explicit non-machine-specific inputs.
4. Rebuild the pruned portable distribution and pass the complete validation matrix with artifacts.
5. Resolve or conclusively classify alpha2 and beta failures.
6. Run sustained memory/stability soak tests and physical-camera/virtual-camera receiving-side validation.
7. Perform vulnerability review of Python 3.8-era pinned dependencies and native binaries.
8. Preserve privacy invariants and publish clear responsible-use/consent/disclosure guidance.
9. Produce signed hashes/manifests and a final SBOM matching the exact candidate.
10. Decide product license and distribution terms explicitly.

## Current commercial readiness score

- Diagnostic technical readiness mean: **54/100**
- Legal release eligibility: **0 / blocked**
- Overall release recommendation: **negative**

A positive recommendation would be false precision and unsupported by the evidence.
