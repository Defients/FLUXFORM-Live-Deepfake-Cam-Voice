# COMMERCIALIX Rollback Documentation

## Checkpoint

Pre-modification checkpoint: `recovery/commercialix-pre-20261130-145514`

Reported at creation: approximately 160 MiB. The workspace is not a Git repository, so this checkpoint is the primary rollback mechanism for source/build-script state. The folder is a copy checkpoint, not a verified immutable backup system.

## Files intentionally modified in this pass

- `engine/heartlink.py` — staged DOT lazy-import boundary for alternate engines
- `packaging/build_portable.py` — explicit runtime pruning rules
- `packaging/generate_commercialix_sbom.py` — new provenance artifact generator
- `src/Assembly.cs` — assembly description changed from development build to portable build
- `COMMERCIALIX_*` deliverables and `THIRD_PARTY_NOTICES` — new documentation/provenance artifacts

Generated experimental artifacts under `tests/generated/` are not production source and can be ignored or removed after comparison.

## Rollback procedure

1. Close all FLUXFORM and portable Python worker processes.
2. Preserve current failure artifacts under `tests/generated/` if diagnosis is still needed.
3. Restore modified source/build files from `recovery/commercialix-pre-20261130-145514` using a file comparison tool rather than blindly replacing the whole workspace.
4. At minimum, compare/restore:
   - `engine/heartlink.py`
   - `packaging/build_portable.py`
   - `src/Assembly.cs`
5. Delete only files newly created by this pass if a clean rollback is required:
   - `packaging/generate_commercialix_sbom.py`
   - `COMMERCIALIX_SBOM.json`
   - `COMMERCIALIX_LICENSE_MATRIX.md`
   - `COMMERCIALIX_AUDIT.md`
   - `COMMERCIALIX_ARCHITECTURE.md`
   - `COMMERCIALIX_BENCHMARKS.md`
   - `COMMERCIALIX_RELEASE_READINESS.md`
   - `COMMERCIALIX_ROADMAP.md`
   - `COMMERCIALIX_REGRESSION_REPORT.md`
   - `COMMERCIALIX_ROLLBACK.md`
   - `THIRD_PARTY_NOTICES`
6. Re-run `Build.ps1` to confirm rollback compilation.
7. Re-run `tests/verify_heartlink.py` and at least the heartlink GUI replay validation before treating rollback as complete.

## Portable-tree rollback

The current authoritative pre-prune portable tree is `dist/PORTABLE/FLUXFORM` as it existed before any future rebuild. Do not overwrite it with a pruned build until the pruned candidate passes validation. If a future rebuild regresses:

1. Rename the failed tree rather than deleting it.
2. Restore the prior tree from the pre-rebuild copy/checkpoint.
3. Re-run `portable-check` and the heartlink replay validation.
4. Compare `engine/file-manifest.json` hashes to identify unintended differences.

## Irreversible actions not taken

- No public publication.
- No license notice removal.
- No model redistribution authorization.
- No deletion of the original production DOT/RC3 external source trees.
- No destructive database or user-data operation.
