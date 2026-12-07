## Why

<!-- One concern per PR. Explain the motivation, not just the diff. -->

## What changed

-

## Verification

<!-- Which checks you ran. At minimum the deterministic set in
CONTRIBUTING.md (compileall, verify_shm_protocol, verify_dependency_sync,
verify_artifact_rights). Tick honestly — CI re-runs them. -->

- [ ] GUI shell builds (`Build.ps1`)
- [ ] Deterministic engine checks pass
- [ ] No new private state, checkpoints, media or machine-local paths
      (`packaging/stage_publication.py --verify` stays clean)

## Boundaries

- [ ] This PR does not weaken any privacy gate, validation gate, or hash pin
- [ ] This PR does not add or redistribute model weights, personal
      references, or license-unresolved material
- [ ] Version strings and release-candidate promotion left untouched
