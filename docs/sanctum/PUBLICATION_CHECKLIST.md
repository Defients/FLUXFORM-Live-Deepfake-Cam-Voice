# SANCTUM//GENESIS — Publication Checklist

Ordered, blocking. No step may be skipped or reordered to manufacture readiness.

## Source publication

- [x] Provenance audit complete (`PROVENANCE_MATRIX.md`, `ARTIFACT_RIGHTS.json`)
- [x] Privacy residues sanitized with migration ledger (`PURIFICATION_MIGRATION.json`)
- [x] Publication export allowlist-driven (`packaging/stage_publication.py`), boundary-checked
- [x] Staged-export verification: 117/117 public baseline files and 17/17 overlay files byte-exact against pinned hashes; isolated export copy compileall rc=0, Build.ps1 rc=0, restoration/dependency/rights/SHM checks passed. True fresh-clone verification remains owner/GitHub-flow dependent
- [x] **GPEN restoration implementation excised**: permission-required GPEN restoration glue/model code is excluded from publication; the separately classified RetinaFace implementation subtree is retained and boundary-tested. Functional consequence documented: public-core distributions cannot execute GPEN restoration.
- [x] Restage export with SANCTUM/CONTINUUM changes (NEXUS, degradation, sanitized pins, docs)
- [x] README honest-status review (public-core restoration limitation, user-acquired checkpoints, restrictions)
- [x] `docs/RESPONSIBLE-USE.md` linked from README
- [ ] Owner review of tracked-file inventory (`git ls-files`)
- [ ] Owner license + brand sign-off
- [ ] Owner authorization for `gh repo create` — **private first**, never public before all gates

## Binary publication (core candidate)

- [x] Checkpoint-free core build mode implemented (`--core`, `PUBLIC_CORE_CANDIDATE`)
- [x] Core application degrades gracefully without checkpoints (NEXUS gating)
- [x] Core candidate structural validation + honest degradation evidence (`core-win64-20261206T042428Z`; public-core release matrix and `verify_core_degradation.py`)
- [ ] Privacy inventory zero-hit on core archives
- [ ] CUDA redistribution counsel resolution (or pip-provisioning fallback)
- [ ] GPEN successor qualification (the public core is honest without restoration, but full transformation requires a qualified replacement or private full build)
- [ ] Owner authorization for release upload

## VOXTRIX add-on publication

- [x] Byte/tensor identification of ContentVec/RMVPE weights vs upstream artifacts
- [x] RMVPE release boundary: weight excluded from source/add-on; pinned user-initiated download implemented
- [x] deffy starter-voice owner attestation recorded
- [ ] Owner decision: ContentVec sign-off
- [ ] Native host redistribution review (opus BSD, runtime libs)

## Website activation (FLUXFORM.LIVE)

- [ ] Requires: public repo URL, approved asset URLs, sizes, SHA-256, honest availability messaging
- [ ] Source-only launch messaging documented as an owner option (no binary yet)
- [ ] No activation of placeholder/private links — currently correctly inert
