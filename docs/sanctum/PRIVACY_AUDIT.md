# SANCTUM//PRIVACY — Audit & Purification Record

## Completed remediations (this audit)

| Finding | Disposition | Evidence |
|---|---|---|
| `vendor/dot/run_omnitrix.bat` embedded `<DOT-HOME>\miniconda3\envs\dot-clean\python.exe` | **Sanitized** via explicit pin migration | docs/sanctum/PURIFICATION_MIGRATION.json — original hash `e32d599f…` → sanitized `79047284…`; CRLF preserved; pin chain (`source_hashes.json` → `SOURCE_MANIFEST` constants in `heartlink.py`, `portable_runtime.py`, `benchmark_parity.py`) migrated atomically; runtime behavior unchanged (the launcher is never executed by the portable runtime) |
| `vendor/fluxrefine/rc3/README.txt` embedded `<PRIVATE-PROJECTS>\FLUXREFINE\release-0.1` | **Sanitized** | same ledger — `485404b1…` → `51463773…`; documentation-only file, unpinned |
| Editable-install `__editable__.dot*.pth` + devshell scripts inside portable runtime site-packages | **Pruned at build** | `build_portable.py` archive scrub (LIBERATION, retained) |
| FLUXIDENTITY.md example embedding private directory naming | **Neutralized** (LIBERATION) | staged export verified |

## Inventory posture

- `packaging/release_inventory.py` scans archives for machine markers (`<DOT-HOME>`,
  `<PRIVATE-PROJECTS>`, usernames, conda paths). It is a mandatory candidate gate,
  not an advisory.
- User-controlled folders (`settings/`, `identities/`, `faces/`, `recordings/`)
  ship empty-with-README; `audit_release_zip` rejects any user-state payload
  entries inside release zips.
- No credentials, tokens, camera device serials, personal portraits, or voice
  recordings exist in the repository or build inputs. The demo avatar is
  locally generated synthetic artwork (documented in `assets/README.txt`).
- Git history of the publication export starts clean (no prior sensitive
  content — the export is allowlist-built, not filtered-after-the-fact).

## Residues accepted with justification

None in the SANCTUM build chain. (LIBERATION's two pinned-file residues were
exactly the ones migrated above.)

## Verification obligations going forward

1. Every candidate must pass `release_inventory.py` with zero machine-marker hits.
2. Every publication export must pass the boundary check in `stage_publication.py`.
3. `tests/clean_gui_validation.ps1` / `clean_portable_check.ps1` remain part of
   qualification.
