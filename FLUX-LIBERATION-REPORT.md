# FLUX//LIBERATION — Publication & Distribution Engineering Report

Generated: 2026-12-05 · Scope: FLUXFORM desktop application (FLUXFORM.LIVE excluded)

---

## 1. Distribution strategy selected

**Hybrid B + C — open-source application with modular runtime and
user-acquired dependencies.**

| Strategy | Verdict | Evidence |
|---|---|---|
| A — complete open-source app + fully redistributable portable releases | **Blocked** | SimSwap generator (CC-BY-NC), ArcFace/RetinaFace (research/non-commercial), GPEN (academic/unresolved), BiSeNet (unverified), HuBERT/RMVPE (unresolved). CUDA/cuDNN notices pending counsel review. |
| B — open-source app + modular runtime distribution | **Partially achievable** | All permissive-licensed runtime components are redistributable with notices; the restricted set is only the checkpoints. Pipeline exists; activation waits on checkpoint licensing. |
| C — open-source app + externally acquired dependencies | **Selected** | Hash-pin infrastructure already enforces exact artifacts; documented acquisition is a first-class workflow. |
| D — progressive backend replacement | **Documented path** | Engine already sits behind `heartlink`/`portal_worker` boundaries; replacement candidates tracked in the eligibility matrix. Not implemented — no verified quality-parity replacement exists today. |
| E — public development preview | **Included in B+C** | The published source is complete and buildable, not a crippled preview. |

## 2. Repository deliverable

Clean export staged at `artifacts/publication/FLUXFORM/` by the new
allowlist-driven tool `packaging/stage_publication.py` (itself shipped in
the repo — the boundary is reproducible, not manual).

- **413 tracked files, ~17.5 MB total** (9.7 MB tree + 7.8 MB .git),
  5 commits on `main`
- Export verification: **clean** — no private markers, no restricted file
  types, no symlinks, required-files check passed
- `Build.ps1` inside the export compiles `FLUXFORM.exe` successfully
- `tests/verify_shm_protocol.py` passes 44/44 inside the export
- **Fresh-clone verification:** all 129 hash-pinned vendored files verify
  byte-exact (SHA-256 vs `source_hashes.json`) after a gitattributes
  ordering fix — extension rules had silently overridden the
  `vendor/** -text` byte-exactness guard; reordered + renormalized,
  confirmed in a real `git clone` test

### What the export contains

| Path | Contents |
|---|---|
| `src/` | complete WinForms shell (29 files) |
| `engine/` | worker, heartlink bridge, cosmetrix, registry, SHM transport, portable_runtime, parameter_registry.json |
| `vendor/dot/` | audited DOT + FLUXREFINE integration source (BSD-3 + first-party), LICENSE, configs, scripts, `saved_models/README.md` placeholder |
| `vendor/fluxrefine/rc3/` | RC3 overlay + hash manifests |
| `voxtrix/native/` | Rust workspace (host, bridge, neural, lab, defreal crates, vendored opus) minus `target/` |
| `voxtrix/worker/` | first-party worker + MIT RVC extraction minus `assets/*.bin|*.pt` |
| `packaging/` | full release pipeline incl. `stage_publication.py` |
| `tests/` | validation harnesses + synthetic fixtures (art0/art1/art1-blemish) |
| `docs/` | commercialix audit set, voxtrix ADRs/phases, session reports, product docs, new publication docs |
| `assets/screenshots/` | 13 verified clean UI captures |
| `.github/workflows/` | `ci.yml` + `release-qualification.yml` |
| root | README.md, LICENSE (Apache-2.0), NOTICE, SECURITY.md, CONTRIBUTING.md, BUILDING.md, README.txt, THIRD-PARTY.txt, THIRD_PARTY_NOTICES, FLUXIDENTITY.md, AGENTS.md, .gitignore, .gitattributes, Build scripts, brand assets |

### What is excluded (and enforced)

- `faces/` (personal face references incl. `me-v2.png`), `settings/`,
  `diagnostics/`, `identities/`, `recordings/`
- `runtime/`, `repair/`, `voxtrix/runtime-dev/`, `voxtrix/native/target/`
- `dist/`, `artifacts/`, `RELEASE/`, `recovery/`, `audit-out/` (except the
  verified screenshots), `FLUXFORM.LIVE/`
- `vendor/dot/saved_models/*` (all 637 MB of checkpoints),
  `voxtrix/worker/rvc_core/assets/*.{bin,pt}`
- `derma_targets.json`, `trachea_target.json` (personal facial/body marks —
  already stripped from shipped trees by `build_portable.py`)
- `packaging/portable-build.config.json`, `update_zip_entries.ps1`,
  all `__pycache__`, root symlinks (`assets`, `repair`, `runtime`, `vendor`)
- `.stage-manifest.json` (staging provenance artifact)

### Path hygiene

- Hardcoded machine paths removed at source: `src/Validation.cs` now reads
  `FLUXFORM_DOT_ROOT`; `tests/voxtrix_host_check.py`,
  `tests/VoxtrixHostCheck.cs`, `tests/clean_*.ps1` parameterized
- Remaining machine-path references in docs are rewritten at stage time to
  placeholders (`<FLUXFORM-ROOT>`, `<VOICE-MODELS>`, `<DOT-HOME>`, …)
- `vendor/dot/run_omnitrix.bat` retains `<DOT-HOME>` strings — it is
  hash-pinned in `source_hashes.json` and already ships in release
  archives; exempt by design
- `vendor/**` and `voxtrix/**` carry `-text` in `.gitattributes` so pinned
  content round-trips byte-exact

## 3. Dependency eligibility (updated matrix)

Full artifact-level record: `docs/DEPENDENCY-ELIGIBILITY.md`
(SHA-256-pinned). Summary:

- **Eligible:** all FLUXFORM first-party source; DOT (BSD-3); RC3 overlay;
  RVC code (MIT); opus (BSD-3); brand assets; synthetic test fixtures.
- **Eligible-with-obligations:** Python runtimes, PyTorch/NumPy/OpenCV/
  MediaPipe et al. (per-package notices retained in `*.dist-info`);
  libsndfile (LGPL-2.1 dynamic); praat-parselmouth is **excluded** (GPLv3)
  and already removed from the F0 path.
- **User-acquired (never distributed):** SimSwap 224 generator
  `24caf144…`, ArcFace `52ea5ce4…`, BiSeNet `468e13ca…`, GPEN-BFR-256
  `56ba6ed9…`, RetinaFace-R50 `6d1de9c9…`, HuBERT `cc8c20f4…`,
  RMVPE `6d62215f…`, user RVC `.pth`/`.index`.
- **Unverified:** CUDA/cuDNN wheel-bundled binaries (NVIDIA terms review
  needed before public *binary* redistribution); tomli/typing_extensions/
  wheel/zipp metadata gaps (low risk).

## 4. Licensing

- **Recommendation: Apache-2.0** — staged as `LICENSE`. Rationale: every
  bundled dependency is permissive (MIT/BSD/Apache), so no copyleft
  conflict; Apache §6 trademark clause reserves CORRUPTURE™/FLUXFORM marks;
  patent grant suits a contribution-accepting project. MIT is the simpler
  fallback if the owner prefers.
- `NOTICE` aggregates attribution; `THIRD_PARTY_NOTICES` +
  `THIRD-PARTY.txt` retained; `docs/commercialix/` holds the audit history.
- **Owner decision required:** confirm Apache-2.0 (or pick MIT) before
  flipping visibility public. This is the single licensing sign-off.

## 5. Reproducible development environment

A clean checkout supports, in order:

1. `Build.ps1` → `dist/HEARTLINK/FLUXFORM/` (GUI + engine scripts) — no
   external inputs needed.
2. `tests/verify_shm_protocol.py` with host Python + numpy — runs today.
3. Runtime-gated checks (`verify_registry`, `verify_cosmetrix`,
   `verify_roi_compositor`) against an acquired runtime — documented in
   CONTRIBUTING.md.
4. Full candidate build via `packaging/build_portable.py` +
   `portable-build.config.json` — explicit inputs only, already enforced.
5. Model acquisition + hash-verified import — `docs/GETTING-MODELS.md`.
6. VOXTRIX native — `cargo check` verified locally on this workspace.

## 6. CI / release workflows

`.github/workflows/ci.yml` (GitHub-hosted, windows-latest, `contents: read`):

- WinForms build via inbox `csc.exe` + staging completeness check
- `compileall` over engine/packaging/tests
- `verify_shm_protocol` (44 checks)
- Version-truth check (Assembly.cs ⇔ Portal.cs ⇔ README.txt)
- Packaging integrity (config schema, script help/parse)
- Publication-boundary self-check (re-stages export + `--verify`)
- `cargo check` for `voxtrix/native`

`.github/workflows/release-qualification.yml` — manual `workflow_dispatch`
on `[self-hosted, windows, gpu]`: full candidate build → base validation →
combined voice validation → release gate → license inventory → evidence
artifacts. Never publishes a release.

## 7. Release qualification — candidate `portable-win64-20261205T084431Z` **VALIDATED**

### Root causes found and fixed this session

1. **Stale payload (220426Z candidate):** the Dec 4 candidate predated Dec 5
   engine/registry changes — the inference stamp honestly refused
   ("workspace engine/heartlink.py differs from the tree payload") and
   `verify_registry` failed (0 dermatrix keys in the old payload). The
   drift guard worked exactly as designed; the fix was a fresh build, not
   a relaxed check.
2. **alpha3 instant rc=2:** the UNLEASHED-import case requires the audited
   reference DOT checkout. Machine-path removal (`FLUXFORM_DOT_ROOT` env)
   left validation without a way to supply it. Fixed:
   `validate_release.py --reference-dot` (+ env fallback), wired into
   `release-qualification.yml`.
3. **`release_combined` never recorded:** nothing wrote
   `validation.release_combined` into candidate.json, so the gate could
   never pass a voice-bearing candidate even when validation succeeded.
   Fixed: `validate_release.py --record-combined`.
4. **Workflow arg bug:** the combined step passed `--model/--index` but
   `validate_release.py` expects `--voice-model/--voice-index`; also the
   extraction target needed the `FLUXFORM` tree subpath. Both fixed.

### Final evidence chain (all green)

| Gate | Result |
|---|---|
| Candidate build | base 3,070.6 MiB zip / 5,122.6 MiB tree; voice add-on 3,579.0 MiB zip / 5,776.1 MiB tree; multipart `.part001/002` + `.parts.json` per asset |
| Base validation (in-place, stamp inside window) | **14/14 PASSED** in 416s |
| Combined base+voice (clean archive extraction) | **15/15 PASSED** in 895s, incl. `voice_packaged` 480s (60s cases, authorized RVC fixture) |
| Inference stamp | build-scoped, written inside validation window, RTX 4060 Ti, 14.2 fps active-processed |
| Release gate | **VALIDATED** — evidence checks passed, fresh structural recheck passed |
| License/privacy inventory | **failed** — see §7a |

One `verify_heartlink` cold-start retry and one `beta` retry (both
documented load-sensitive steps, passing warm) — consistent with
`RETRY_ONCE_STEPS`; no gate weakening anywhere.

### 7a. Privacy-inventory residues (binary-distribution hygiene)

`release_inventory.py` flags machine-marker strings inside the archives.
All are dead/inert on end-user machines, but they are genuine privacy
residues that must not ship publicly:

- **Fixed in pipeline for the next build:** editable-install
  `__editable__.dot-1.4.0.pth` + `dot-1.4.0.dist-info` (hard-coded dev
  checkout path; vendored `sys.path.insert(0, vendor/dot/src)` always wins,
  verified), POSIX devshell tools (`c_rehash.pl`, `gdbus-codegen`,
  `glib-gettextize`, `icu-config`, `pcre2-config`, `sdl2-config`) — added
  to `RUNTIME_PRUNE_PATHS` in `build_portable.py`. `FLUXIDENTITY.md` doc
  example neutralized (`./voices/example/model.pth`).
- **Owner disposition (hash-pinned audit artifacts):**
  `vendor/dot/run_omnitrix.bat` and `vendor/fluxrefine/rc3/README.txt`
  embed machine paths but are pinned in `source_hashes.json` — removing
  them invalidates the RC3/DOT source-integrity verification. Options:
  owner-approved re-pin excluding inert launch scripts, or documented
  acceptance as inert residues.
- **Inert residues (no action):** conda `Library` text configs and
  `Scripts/numba|pycc` shebangs — embedded install prefixes in files never
  loaded by inference.

These do not affect the technical validation verdict and are independent
of the checkpoint-licensing block below — but a public binary release must
not happen before a re-built archive passes the inventory scan.

## 8. GitHub upload procedure

Exact steps live in `docs/GITHUB-SETUP.md`. Summary:

1. `stage_publication.py --dest artifacts/publication/FLUXFORM` (done)
2. `git init -b main` + initial commits (done)
3. `gh repo create FLUXFORM --private --source . --remote origin --push`
   — **owner action** (requires their GitHub auth; not performed)
4. Metadata: description, topics, website link — suggested in doc
5. Flip public only after the owner checklist (license sign-off, brand
   approval, `git ls-files` review)

## 9. FLUXFORM.LIVE integration

No move required. `FLUXFORM.LIVE/src/config/release.ts` already implements
the complete gated manifest (`publicSourceUrl`, `releasePackages`,
`approved` flags, multipart asset validation). When the repo is public:
set `publicSourceUrl = 'https://github.com/<owner>/FLUXFORM'`; populate
`releasePackages` only when gated releases exist. No website changes were
made.

## 10. Readiness scoreboard

| Dimension | Status | Evidence |
|---|---|---|
| Private source repository readiness | **READY** | staged export verified clean; git initialized; builds pass |
| Public source repository readiness | **CONDITIONAL** | everything technical is done; needs owner license sign-off + brand approval + `git ls-files` review, then private→public flip |
| Open-source licensing readiness | **CONDITIONAL** | Apache-2.0 staged and compatible with all bundled source licenses; owner must confirm choice |
| Base application distribution readiness | **BLOCKED** | candidate **technically VALIDATED** (gate passed 2026-12-05 — first in project history) but redistribution blocked by checkpoint licenses (SimSwap/ArcFace/RetinaFace/GPEN/BiSeNet) + inventory residues (scrub implemented for next build; 2 hash-pinned inert files need owner disposition); CUDA counsel review pending |
| VOXTRIX distribution readiness | **BLOCKED** | `voice_packaged` validation passes technically; HuBERT/RMVPE weight-level licensing unresolved (LA-1/LA-2) |
| GitHub Releases readiness | **CONDITIONAL** | full pipeline proven end-to-end on a validated candidate: build → base+combined validation → gate → multipart assets + SHA256SUMS; no license-eligible binary payload yet |
| Website download activation readiness | **BLOCKED (correctly)** | release.ts gates hold until real approved assets exist — do not wire fictional links |

## 11. Remaining owner decisions (the complete list)

1. **License:** confirm Apache-2.0 (staged) or elect MIT → flip `LICENSE`.
2. **Visibility:** approve private→public after checklist review.
3. **Branding:** approve `ff-icon.*` + screenshots for public use.
4. **Checkpoints:** decide pursuit order for replacement/separate licensing
   (biggest lever on binary distribution). Recommendation: ArcFace →
   InsightFace commercial license inquiry; SimSwap generator → keep
   user-acquired until a clean replacement exists.
5. **GitHub remote:** create `FLUXFORM` under owner account (their auth).
6. **CUDA redistribution:** counsel review of NVIDIA wheel-bundled library
   terms before publishing runtime-bearing archives.
7. **Hash-pinned inert residues:** decide whether `run_omnitrix.bat` and
   the RC3 `README.txt` (both embed machine paths, both pinned in
   `source_hashes.json`) get a re-pin excluding them from shipped trees,
   or documented acceptance as inert residues. Only relevant once binary
   distribution unblocks.
8. **Validated candidate disposition:** `portable-win64-20261205T084431Z`
   is gate-validated; decide whether it remains the reference build for
   private use (it cannot be publicly distributed — checkpoint licenses).

## 12. What was preserved

No existing functionality was removed from the working tree. Additions:
`packaging/stage_publication.py`, `packaging/finish_candidate.py`,
`docs/{DEPENDENCY-ELIGIBILITY,GETTING-MODELS,DISTRIBUTION,GITHUB-SETUP,
README}.md`, `README.md`, `LICENSE`, `NOTICE`, `CONTRIBUTING.md`,
`SECURITY.md`, `.gitignore`, `.gitattributes`,
`.github/workflows/{ci,release-qualification}.yml`.
Modified: `src/Validation.cs` (env-based reference root),
`tests/validate_release.py` (`--reference-dot`, `--record-combined`,
step-env plumbing), `tests/voxtrix_host_check.py`,
`tests/VoxtrixHostCheck.cs`, `tests/clean_{gui_validation,portable_check}.ps1`
(parameterized), `packaging/build_portable.py` (privacy-residue prune
additions), `FLUXIDENTITY.md` (neutral doc example paths),
`BUILDING.md`, `AGENTS.md`.

Validation tooling was strengthened, never weakened: every new gate
failure received a root-cause fix in the pipeline or harness, and both
validation matrices plus the release gate pass with their original
assertions intact.

---

**FLUXFORM — REALITY IS EDITABLE.**
