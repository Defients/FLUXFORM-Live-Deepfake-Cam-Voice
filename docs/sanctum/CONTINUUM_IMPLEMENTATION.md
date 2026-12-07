# FLUX//CONTINUUM — Implementation State

Date: 2026-12-06
Status: implemented through the rights-aware provider seam, manifest partition,
NEXUS dependency separation, and checkpoint-free core packaging/validation path.

## Implemented architecture

1. **Rights-correct restoration boundary**
   - The public DOT source manifest now includes the separately classified
     `gpen/retinaface/` implementation subtree.
   - `restricted_gpen_hashes.json` contains only the permission-required GPEN
     restoration glue/model implementation: GPEN package glue, `align_faces.py`,
     `face_enhancement.py`, and `face_model/`.
   - Restricted files are verified when `face_enhancement.py` or `face_model/`
     is present. Their absence in a public core is expected and is not treated
     as corruption.
   - Manifest constants remain paired across `engine/heartlink.py`,
     `engine/portable_runtime.py`, and `tests/benchmark_parity.py`; the migration
     ledger is `docs/sanctum/CONTINUUM_MIGRATION.json`.

2. **Dynamic restoration provider seam**
   - RC3 `dot.commons.model_option` no longer statically imports
     `dot.gpen.face_enhancement`.
   - `dot.restoration.load_restoration_provider` is the single trusted provider
     construction boundary. It does not load arbitrary user-supplied Python paths.
   - In a private full tree the configured `gpen_256` path constructs the legacy
     GPEN provider and annotates it as `gpen-legacy` / `PERMISSION_REQUIRED`.
   - In a public core the same request raises `RestorationUnavailable` with an
     explicit permission/public-core explanation rather than an import error.
   - Effective configuration and telemetry expose `restoration_provider`,
     `restoration_provider_rights`, and provider-neutral `restoration_mean` while
     retaining legacy GPEN keys for compatibility.

3. **Publication and portable-core separation**
   - Publication staging retains `gpen/retinaface/` and excludes GPEN restoration
     glue/model code. Post-stage verification treats any non-retinaface file under
     `gpen/` as a violation.
   - `build_portable.py --core` produces `PUBLIC_CORE_CANDIDATE` trees with zero
     checkpoints and the same selective source boundary.
   - All three RC3 manifests (`source`, `update`, `restricted_gpen`) are required,
     copied, and included in input provenance.
   - Portable validation is checkpoint-free aware: missing checkpoints and the
     intentionally unresolved model configuration are warnings in a core artifact,
     not false corruption claims.

4. **NEXUS dependency semantics**
   - Python `engine/dependencies.py` remains authoritative; C#
     `src/Dependencies.cs` mirrors it and is regression-checked by
     `tests/verify_dependency_sync.py`.
   - Dependencies are role-separated into `core_visual_swap`, `restoration`,
     `voice_runtime`, and `optional_inactive`.
   - Readiness distinguishes core visual checkpoints, restoration artifacts, and
     presence of the active restoration implementation. The composite visual gate
     remains fail-closed for the current GPEN Legacy configuration.
   - The GUI now states when checkpoint import alone cannot enable restoration
     because the GPEN implementation is not part of the distribution.

5. **Validation additions**
   - `tests/verify_restoration_boundary.py` proves no static GPEN import occurs,
     verifies the absent-provider error in a core/public tree, and verifies that
     the cleared RetinaFace subtree remains importable.
   - `tests/verify_artifact_rights.py` validates the machine-readable rights
     schema and the public-core eligibility invariant.
   - `tests/verify_dependency_sync.py` keeps the Python and C# dependency tables
     synchronized.
   - `tests/validate_release.py` auto-detects checkpoint-free core candidates and
     records inference-dependent steps as skipped rather than pretending they ran.
   - `tests/verify_core_degradation.py` proves that a public-core tree refuses
     transformation honestly and identifies the missing restoration implementation.
   - `tests/verify_publication_integrity.py` verifies pinned byte-exactness and
     the RetinaFace/restricted-GPEN boundary in the publication export.

## Evidence already collected

- Private real inference after repartition: `verify-heartlink-repartitioned.log`;
  230 transmitted frames, provider `gpen-legacy`, restoration telemetry present.
- Private portable validation: `portable-check-private-final.log`; 15 passed,
  0 warnings, 0 failures.
- Publication staging/verification: final export verification clean (459 files,
  9.6 MiB). `verify_publication_integrity.py` passed: 117/117 public baseline
  files and 17/17 overlay files byte-exact; all 12 restricted GPEN restoration
  entries absent; 18 RetinaFace implementation entries retained.
- Isolated export-copy verification: `Build.ps1` rc=0, Python compileall rc=0,
  restoration boundary/dependency/artifact-rights checks passed, and SHM protocol
  61/61 passed.
- Publication restoration boundary: restricted implementation absent, provider
  error correct, RetinaFace retained/importable.
- Core candidate `core-win64-20261206T042428Z`: build completed with zero
  checkpoints, RetinaFace retained, GPEN restoration implementation absent, all
  three RC3 manifests present. Public-core release validation passed 10/10:
  structural, registry, SHM, ROI, restoration boundary, dependency sync,
  artifact rights, SPECTRIX audit, core degradation, and COSMETRIX. Nine
  inference-dependent steps were explicitly recorded as skipped.
- Core degradation evidence: GUI synthetic-inference smoke refuses transformation,
  names the missing restoration implementation, states that checkpoint import
  alone cannot enable it, and does not misidentify restoration absence as a core
  visual-swap checkpoint problem.
- Protocol validation: 61/61 shared-memory/output-policy checks passed.
- ROI compositor validation: 12/12 cases passed.
- COSMETRIX final renderer validation passed; mean 6.94 ms, p95 8.33 ms.
- DERMATRIX real-pipeline validation passed.
- Identity transition validation passed, including persistent rejection hold,
  recovery crossfade, and explicit-stop black fail-closed behavior.
- Artifact-rights validation: 16 artifacts passed.
- Dependency mirror validation: 8 entries passed.
- C# shell build passed; only pre-existing CS0649 warnings remain.


## Phase 4 evidence-harness foundation

Isolated restoration bakeoff infrastructure was added after the core release
validation without changing production behavior:

- `tests/restoration_capture.py` captures exact crop-native backend input/output
  pairs with monotonic invocation metadata and SHA-256 payload verification.
- `tests/verify_heartlink.py` performs capture only through a test-local
  monkeypatch when fixture environment variables are explicitly set.
- `tests/benchmark_restoration.py` provides repeated trials, warmup separation,
  fixture integrity checks, latency distributions, memory statistics,
  reference-output comparison, and temporal deltas.
- Adapters currently limited to `gpen-legacy` and `none`; no successor backend
  was downloaded, vendored, integrated, or selected.
- Synthetic replay smoke evidence validated the harness boundary. This is not
  adoption evidence and does not satisfy the diverse-fixture or quality-review
  requirements.

See `docs/sanctum/RESTORATION_BAKEOFF.md` for commands, measurements, and
remaining gates.

## Restoration successor rights review

A primary-source rights pass is now recorded in
`docs/sanctum/RESTORATION_RIGHTS_REVIEW.md` and machine-readable candidate rows
in `ARTIFACT_RIGHTS.json`. RestoreFormer++ and VQFR remain benchmark candidates
subject to file-level audit; GFPGAN is rights-disadvantaged because its own
license includes restrictive NVIDIA/DFDNet upstream exceptions. All candidate
pretrained weights remain unverified for production adoption, especially because
FFHQ training lineage is CC-BY-NC-SA. No candidate code or weights were
downloaded.

## Intentional behavior and remaining limitations

- No replacement restoration backend has been adopted. GFPGAN is **not** treated
  as a clean permissive replacement because of its upstream license exceptions;
  VQFR, RestoreFormer++, CFRNet, or any other candidate still require rights,
  quality, identity-consistency, latency, memory, and stability qualification.
- The public core can be imported, inspected, validated, packaged and extended,
  but it cannot execute legacy GPEN restoration. Full transformation remains a
  private-full-build capability until a qualified replacement exists.
- A restoration-absent degraded transformation mode was **not** enabled. The
  approved plan made that behavior owner-gated; the current product therefore
  remains conservative and fail-closed.
- Checkpoint-free core validation is structural/static plus non-inference GUI
  and renderer checks. Inference-dependent release steps are explicitly skipped
  in core mode, not marked as passed.
- Phase 4 successor candidate bakeoff has not been executed. Harness
  infrastructure now exists, but candidate implementations/weights were not
  acquired and no successor adapter was integrated. Candidate acquisition and
  any production integration remain owner-approved work; negative or absent
  evidence is not treated as a rejection of any candidate.
- True fresh-clone verification from a committed public repository remains
  owner/GitHub-flow dependent. The completed evidence is byte-exact staged-export
  verification plus isolated export-copy build/test validation.
