# SANCTUM//FORGE — Distribution Architecture

FLUXFORM distributes as modular layers. Nothing with unresolved redistribution
rights is ever bundled in a public artifact.

## Layers

### Layer A — FLUXFORM Core (`PUBLIC_CORE_CANDIDATE`)
The checkpoint-free application: PORTAL shell, engine staging, registry,
FLUX//IDENTITY, camera setup, diagnostics, FLUX//NEXUS dependency center,
onboarding, documentation, vendored first-party/BSD/MIT implementation code,
private Python runtime (interpreter + pip packages as installed by upstream
indexes).

- Builds with `packaging/build_portable.py --core` (candidate id prefix `core-win64-`).
- `copytree(app, dest)` staging inheritance of `vendor/` is pruned in core mode;
  vendored content enters only through the authoritative `copy_dot`/`copy_rc3` paths.
- `candidate.json` records `distribution_class: PUBLIC_CORE_CANDIDATE`, `checkpoint_free: true`.
- The application starts, renders all workspaces, discovers cameras, runs
  portable diagnostics, and manages dependencies without any checkpoint present.
  Starting the visual engine without required checkpoints is blocked with an
  actionable dependency-center message — never a crash or black window.

### Layer B — Visual runtime
Same artifact as Layer A in the current packaging: the runtime is pip-provisioned
CPython+CUDA wheels, whose intended upstream distribution mechanism is pip
installation. Bundling the provisioned runtime in the core zip is the portable
convenience copy; CUDA redistribution remains flagged for counsel review
(`UNVERIFIED for bundling` — see PROVENANCE_MATRIX §6). If review refuses it,
the fallback architecture is installer-time pip provisioning (NEXUS-directed);
no redesign is required because the runtime is already externally acquired in
the build pipeline.

### Layer C — Visual model dependencies (never bundled)
SimSwap generator, ArcFace, RetinaFace, GPEN checkpoints: user-acquired through
FLUX//NEXUS with SHA-256 pinned import. BiSeNet/ResNet18 are optional and
inactive (`use_mask=false` in every shipped configuration — neither file is
ever loaded at runtime).

### Layer D — VOXTRIX add-on (optional)
Independent zip. RVC-core code (MIT) + native host + owner-attested `deffy`
starter voice. ContentVec is `CLEARED_WITH_OBLIGATIONS` pending owner sign-off.
`rmvpe.pt` is never shipped; the packaged helper performs an explicit
user-initiated download from the pinned RVC upstream mirror and verifies bytes
and SHA-256 before use. User `.pth`/`.index` voice models remain user-controlled
data, never shipped.

### Layer E — Compatibility runtimes
The NEXUS dependency table is data-driven (`engine/dependencies.py` +
`src/Dependencies.cs` mirrors); future backends register as new entries without
architecture changes. See BACKEND_INDEPENDENCE_ROADMAP.md.

## Distribution classes

| Class | Meaning |
|---|---|
| `PRIVATE_REFERENCE` | full internal candidate incl. checkpoints (Golden Master class); never published |
| `PUBLIC_CORE_CANDIDATE` | checkpoint-free core; publishable once all gates pass |
| `PUBLIC_VOXTRIX_RUNTIME_CANDIDATE` | voice add-on once weight verification completes |
| `PUBLIC_ELIGIBLE` | all applicable gates green; owner authorization still required for publication |
| `BLOCKED` | any unresolved applicable gate |

## Qualification gates (independent dimensions)

1. Structural integrity — archive manifests, multipart, SHA256SUMS.
2. Technical functionality — validation suite on the candidate.
3. Privacy inventory — `release_inventory.py` machine-marker scan.
4. Dependency provenance — PROVENANCE_MATRIX classifications current.
5. Redistribution eligibility — no artifact in the package carries unresolved rights.
6. Documentation completeness — README/GETTING-MODELS/DISTRIBUTION accurate for the artifact.
7. Clean-environment validation — pristine install evidence (CLEAN_INSTALL_VALIDATION.md).
8. Release evidence — candidate.json + gate verdict + validation logs.

Public eligibility requires every applicable dimension PASS. The Golden Master
remains a `PRIVATE_REFERENCE` regression baseline; its technical validation does
not confer distribution eligibility.

## File-level provenance notes for the vendored tree

- `vendor/dot` BSD-3 framework + CC-BY-NC SimSwap + NVIDIA CC-BY-NC-SA files +
  MIT parsing/retinaface/ArcFace implementations + **GPEN restoration glue/model code with no license
  (excluded from publication)** + first-party flux modules.
- Publication export therefore excludes only the GPEN restoration implementation boundary
  (`align_faces.py`, `face_enhancement.py`, `face_model/`, and GPEN package glue) while retaining
  the separately classified `src/dot/gpen/retinaface/` subtree. This boundary is hash-inventoried
  and regression-tested by `tests/verify_restoration_boundary.py`.
