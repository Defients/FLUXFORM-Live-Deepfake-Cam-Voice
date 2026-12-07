# COMMERCIALIX Roadmap

## Completed in this pass

1. Established a recoverable checkpoint at `recovery/commercialix-pre-20261130-145514`.
2. Mapped the production execution path and privacy invariants.
3. Captured fresh replay/distribution baselines.
4. Generated `COMMERCIALIX_SBOM.json`, `COMMERCIALIX_LICENSE_MATRIX.md` and `THIRD_PARTY_NOTICES` from packaged evidence.
5. Added explicit runtime pruning rules to `packaging/build_portable.py` for validated non-production artifacts.
6. Added a staged DOT lazy-import boundary in `engine/heartlink.py` so production SimSwap import does not require alternate-engine dependencies.
7. Revalidated the stripped candidate engine path with `tests/verify_heartlink.py` returning 0.
8. Updated assembly description from development build to portable build and verified C# compilation.
9. Corrected pruning hypotheses empirically: `torch/testing` is required by torch import; MediaPipe module folders cannot be wholesale deleted; `scipy` is currently required by skimage import.

## Immediate next engineering work

1. Rebuild `dist/PORTABLE/FLUXFORM` using the updated packaging script with `--no-zip` first.
2. Run portable-check, verify_heartlink, registry/ROI/test/alpha1/alpha3 and heartlink GUI validation on that rebuilt tree.
3. Isolate and classify the alpha2 `-1` termination and beta diagnostics-window failure.
4. Measure exact uncompressed and zipped size reduction after a real rebuild.
5. Preserve the prior portable tree until the rebuilt tree passes validation.

## High-value performance investigations

1. Determine why the shared host-pixel mouth/midline stage consumes about 12 ms when PHILTRIX/LIPTRIX are inactive in neutral profiles; separate necessary OCULAR work from unnecessary mouth work.
2. Measure GPEN crop/native route alternatives without reducing visual quality.
3. Evaluate detection cadence/one-frame-ahead behavior under occlusion and motion.
4. Inspect host/device transfer counts in compositing and facial refinement.
5. Use reproducible fixed-seed replay inputs and report frame-time percentiles, not only mean FPS.

## Distribution investigations

1. Replace `skimage.transform.SimilarityTransform` usage with a numerically verified local implementation only if parity tests pass; this could eventually remove the skimage/scipy chain but is high regression risk.
2. Evaluate a production-specific PyTorch/CUDA build or vendor-supported inference runtime. Do not delete direct CUDA loader dependencies from the existing wheel.
3. Remove machine-specific build defaults or replace them with explicit configuration.
4. Consider hardware-tier distribution variants only after legal clearance.

## Legal/product work

1. Obtain commercial rights or replace restricted models.
2. Select the outbound project license.
3. Counsel review of CUDA/cuDNN redistribution terms, model cards and training-data downstream restrictions.
4. Add first-launch consent/responsible-use disclosure and hardware expectation messaging.
5. Decide whether the product remains free/portable/tip-supported as directed.

## Non-goals

- No subscriptions, forced authentication, paywalls, remote processing or telemetry.
- No speculative rewrite of the WinForms shell or engine process boundary.
- No benchmark optimization that sacrifices visual quality, privacy gates or stability.
