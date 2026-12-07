# SANCTUM//TRIALS — Clean-Install Validation Record

Honest environment labeling: unless stated otherwise, evidence below was produced
on the **development host** using isolated directories. Nothing here is claimed
as independently verified clean-machine (VM/physical) testing — that remains an
owner-side or follow-up validation step, and the checklist marks it accordingly.

## A. Pristine core installation (dependency-state level)

| Check | Result | Evidence |
|---|---|---|
| Dependency inventory on empty root reports all visual/audio required deps `not_installed`, optional ones `optional_inactive` | PASS (dev host, simulated pristine root) | `engine/dependencies.py` inventory run — states exactly `{not_installed, optional_inactive}`, readiness false/false |
| No silent download occurs anywhere in the dependency flow | PASS (code inspection) | NEXUS implements import-from-user-file only; zero network code in `dependencies.py`/`Dependencies.cs` |
| Application integrity validation no longer fails when user-acquired checkpoints are absent | PASS (code) | `portable_runtime.py` model check: absent → `warn` with dependency-center guidance; only present-but-corrupt → `fail` |
| GUI startup without checkpoints | PENDING core candidate completion — see core candidate evidence rows below |

## B/E. Failure-path testing (NEXUS security contract)

| Scenario | Result |
|---|---|
| Wrong-hash import | PASS — refused, nothing installed (`ImportError` before any copy) |
| Path traversal (`../` target escape) | PASS — refused |
| Size mismatch | PASS — refused (size verified alongside hash) |
| Staging corruption | PASS — post-copy re-verify, temp cleaned, nothing activated |
| Insufficient disk space | PASS — pre-flight free-space check with headroom |
| Atomicity | PASS by construction — same-volume temp + `os.replace`/`File.Move`; interrupted imports leave only `.nexus-import-*` temp debris, never partial targets |
| Arbitrary execution | PASS by construction — import copies bytes only; no execution, no deserialization, no archive expansion anywhere in the flow |

## F. Portability / G. Fresh clone

- Fresh-clone byte-exactness: carried from LIBERATION (129/129 pinned files) —
  requires re-run after SANCTUM restage because pins migrated (PURIFICATION).
  Status: **NOT TESTED post-migration** in this session.
- Moved-portable-install operation: **NOT TESTED** this session.

## Core candidate evidence

Recorded in FLUX-SANCTUM-REPORT.md §core-candidate once the build and its
structural validation complete. Clean-VM testing: **NOT TESTED** — requires
infrastructure outside this session.
