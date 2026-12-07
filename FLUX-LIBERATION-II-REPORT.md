# FLUX//GENESIS — LIBERATION II — Engineering Report

**Operation date:** 2026-12-06
**Target:** FLUXFORM — PORTAL 0.4.0-rc1 (REAL-TIME IDENTITY STUDIO)
**Maintainer:** Ðeffy

---

## I. Executive verdicts

| Track | Verdict | Basis |
|---|---|---|
| GitHub **source publication** (content preparation) | **READY** | Fresh export passes boundary, integrity, independent build, and deterministic validation battery. Repository tree committed locally with clean history. |
| **Private repository staging** (remote creation + push) | **CONDITIONALLY READY** | Exact commands prepared (Section VII). Requires maintainer authentication/authorization; `gh` CLI not installed on this machine. |
| **Public repository visibility** | **CONDITIONALLY READY** | No content blocker found. Visibility change is a distinct owner-controlled action per directive; non-commercial posture decision (OD-6) may affect it. |
| **Checkpoint-free core release** | **CONDITIONALLY READY** | Fresh candidate `core-win64-20261206T235440Z` built and passed applicable release validation **10/10** (inference steps correctly skipped in core mode). Not finalized, not promoted: archive generation, checksums, inventory, and explicit maintainer authorization remain. |
| **Full visual transformation release** | **BLOCKED** | GPEN restoration implementation is permission-required and excluded from public core; no license-clean production-ready restoration successor exists (Section V). This is a rights blocker, not an engineering blocker. |
| **Optional VOXTRIX release** | **BLOCKED** | Artifact *identity* now proven for both model artifacts (Section V), but weight-level license grants remain unconfirmed. User voice models are never redistributable regardless. |

---

## II. Publication export evidence

- **Canonical repository tree:** `artifacts/publication/FLUXFORM` — fresh git history, branch `main`, single commit `a7eae54` — *"FLUXFORM PORTAL 0.4.0-rc1 — inaugural source publication"* — **476 files committed**.
- Prior pre-inaugural staging (with tainted exploratory history) fully preserved at `artifacts/publication/FLUXFORM-pre-inaugural-tainted-20261205` — no evidence destroyed.
- **Staging result:** 480 files / 23.8 MiB (`artifacts/liberation2/export-final` is the byte-source).
- **Boundary verification:** clean — zero violations under the hardened scanner (Section III).
- **Pinned integrity:** `verify_publication_integrity.py` PASS — `baseline_files: 117, overlay_files: 17, restricted_absent: 12, restricted_entries: 12, retinaface_files: 18`.
- **Git round-trip byte-exactness:** all **253** `vendor/**`, `voxtrix/**`, `tests/generated/**` files in a fresh clone are byte-identical to the staged export (0 mismatches). Hash-pinned provenance survives publication.
- **Private-marker scan:** zero occurrences of the owner account marker in any exported byte (text and binary), verified both by the scanner and independent grep.
- **Documentation link audit:** every relative link and image path in exported markdown resolves.
- Historical anomaly: exactly one private-account path existed in pre-LIBERATION tooling (`packaging/stage_publication.py`); eliminated by design (Section III).

## III. Publication-boundary hardening (Phase 3)

`packaging/stage_publication.py` was audited and hardened. The boundary now additionally rejects:

1. Private-state-looking identity files (`identity-*.json` patterns).
2. Images outside reviewed image locations (with explicit allowlisted image paths).
3. Forbidden media/model file types in unapproved locations (`.wav`, `.pth`, `.index`, etc.).
4. Backup/private directories (`voxtrix.backup-*` and similar).
5. Private account markers in **binary** as well as text files.
6. Machine-specific absolute paths, with an expanded rewrite map.

Supporting changes:

- **`packaging/privacy_markers.py`** (new): shared private-marker definitions that never hardcode the owner account literal in output or serialized JSON (markers are assembled at runtime from the environment).
- **`packaging/release_inventory.py`**: uses shared marker logic; inventory JSON no longer serializes private marker literals.
- **Negative test:** six planted violation classes in a scratch copy were all detected (exit 2); an over-broad `tools/` rule was removed after it caught legitimate upstream RVC package layout (root `tools/` remains un-allowlisted).
- Vendored non-owner upstream paths (a pinned legacy build path in `run_omnitrix.bat`; an upstream author's example path in `rmvpe.py`) are provenance residue inside hash-pinned third-party files, byte-preserved deliberately — not owner-private data.

## IV. Independent source qualification (Phase 5)

### Build

| Evidence | Result |
|---|---|
| Independent build from export-test tree | PASS — 8,013,824 bytes |
| Independent build from export-final tree (`dist-independent`) | PASS — 8,013,824 bytes, sha256 `9ecc7d5fb5b23e2742a7c4c4bb2e8ebeeaf1548535d1859da31f745a8ee65537` |
| Reproducibility across the two independent export builds | Size-identical (8,013,824); byte-hashes differ because `csc.exe` embeds non-deterministic PE metadata (MVID) — expected, not a defect |
| Dev-tree baseline (session start) | 8,010,240 bytes, sha256 `0dd18c76…d12a` — matches the December 6 audit exactly; the 3.5 KB delta against export builds reflects source edits made in-tree during this session window, since `src/` is byte-identical between dev tree and export |
| `src/Assembly.cs` version | `0.4.0-rc1` confirmed in export |

### Validation results

| Test | Dev tree | Export tree | Notes |
|---|---|---|---|
| `verify_registry.py` (parameter registry) | PASS 257/257 | PASS 257/257 | — |
| `verify_roi_compositor.py` | PASS 12 cases | PASS 12 cases | CUDA-dependent; ran on owner GPU |
| `verify_nulltrix.py` | PASS (full, no skips) | PASS with justified skips | GPEN-coupled pipeline sections explicitly SKIP in public core because restricted implementation is genuinely absent — evidence of the boundary working, not a fabricated pass |
| `verify_cosmetrix.py` | PASS, 0 skipped / 0 failed | n/a (targets file private) | deterministic renderer |
| `verify_cosmetrix_motion.py` | — | PASS | moving-sequence cache/protection |
| `verify_restoration_boundary.py` | PASS | PASS | restricted-absence treated as expected, not corruption |
| `verify_dependency_sync.py` / `verify_artifact_rights.py` | PASS | PASS | 8 dependency-mirror records; 27 artifact-rights records |
| `verify_shm_protocol.py` | PASS | PASS | shared-memory protocol regression |
| `--authoring-test` (in-process GUI state machine) | PASS | — | includes Director, split-comparison, saved-look library |
| `--studio-tour` (real pipeline, replay fixture) | PASS 18/18 cases, 21 steps, ttff 34.1 s | — | procedural replay imagery only |
| `--visual-audit` / `--spectrix-audit` | PASS | — | deterministic compositions |
| **GENESIS per-portrait real-pipeline qualification** (`verify_heartlink.py`, full GPU pipeline) | **PASS ×4** — AEON 272 frames, LYRA 253, ORION 230, VESPER 245; revisions [1,2]; 15–17 fps active processing at 720p | — | first-ever per-portrait qualification evidence; repeated "No face detected" lines are expected occlusion-phase noise, identical in the art0 control run |
| Core candidate release validation | — | **PASS 10/10 applicable steps in 232 s** | candidate `core-win64-20261206T235440Z`; inference steps correctly skipped per core mode |
| Python syntax validation | PASS | PASS | compileall over export |
| CI workflow (`.github/workflows/release-qualification.yml`) | exercises same invariants | — | requires Python 3.12 by design; see compatibility note |

**Test-harness compatibility work** (so the export validates itself honestly):

- **`tests/dot_test_shim.py`** (new): imports selected DOT/overlay modules without dragging the GPEN-coupled production `__init__` chain — used only where coupling is incidental.
- `tests/verify_registry.py`, `tests/verify_roi_compositor.py`, `tests/verify_nulltrix.py`, `tests/benchmark_parity.py` updated; `benchmark_parity.py` now resolves DOT via `FLUXFORM_DOT_ROOT` or vendored tree instead of a hardcoded machine path that rewrote to a non-functional placeholder.
- **Python interpreter note:** system `py -3.12` is now confirmed working on this machine, but it lacks third-party deps (`cv2`/`numpy`); all Python validation must run under the embedded `runtime/python.exe` (or a venv with project deps). This is documented guidance, not a silent substitution.

**Status vocabulary honored:** every result above is PASS / FAIL / SKIPPED-justified / BLOCKED. No ambiguous qualification claims; nothing mocked or historical was counted as fresh.

## V. Licensing & distribution truth (Phase 4 / Phase 7 rights investigation)

Documentation corrections applied:

- `THIRD_PARTY_NOTICES` / `THIRD-PARTY.txt`: stale version `0.3.0-b3` → `0.4.0-rc1`; removed the false "license pending" statement — first-party source is **Apache-2.0**, with the precise scope caveat that the combined distribution is **not** uniformly permissive (SimSwap/NVIDIA-derived material non-commercial; GPEN implementation excluded as permission-required).
- `README.txt`: corrected the VOXTRIX packaging caveat — current portable layout is not yet a self-contained voice runtime; development-tree discovery must not be treated as portable validation.
- `README.md`: corrected split-comparison behavior — **clean output mirrors the armed split comparison with a visible operator warning** (it is not preview-only). Same correction applied to a stale comment in `engine/heartlink.py` and to two security-document claims.
- `docs/voxtrix/LICENSE-AUDIT.md`: byte-identification results recorded (below).
- `docs/DEPENDENCY-ELIGIBILITY.md`, `docs/README.md`, `docs/screenshots/README.md`: reconciled; Creature Display font remains *eligible-with-obligations* under maintainer-attested secured rights (`Prototype.txt` must ship beside redistribution); TEMPO capture is explicitly labelled a layout fixture, not measured performance evidence.

### VOXTRIX artifact byte-identification — new evidence

- **RMVPE** (`assets/rmvpe/rmvpe.pt`, sha256 `6d62215f…c193`): **byte-identical** to upstream `lj1995/VoiceConversionWebUI` `rmvpe.pt` freshly downloaded from Hugging Face. Provenance question closed; weight license still unconfirmed.
- **HuBERT-labeled extractor** (`assets/hubert_base/pytorch_model.bin`, sha256 `cc8c20f4…2ef5`): all **213/213 tensors byte-identical** (shape + content) to the upstream fairseq `checkpoint_best_legacy_500.pt` — the artifact is **ContentVec legacy 500-class** (auspicious3000), a transformers-format conversion, not a modified or distinct model. **Consequence:** the long-standing "Meta HuBERT CC-BY-NC" concern was misdirected; the correct open question is the license grant for ContentVec weights themselves (repo code is MIT; weights trained on LibriSpeech ship without an explicit separate grant). Verification tooling: `artifacts/liberation2/verify_contentvec.py` + reference artifacts in `artifacts/liberation2/upstream-verify/` (private scratch, not exported).
- User voice models (`.pth`/`.index`) remain private user data — never bundled under any outcome.

### Restoration backend (Phase 7B)

- No clean production-ready restoration successor exists. RestoreFormer++/VQFR are implementation-favorable but FFHQ-trained weights with unresolved redistribution lineage; GFPGAN carries NVIDIA StyleGAN2/DFDNet non-commercial exceptions. GPEN implementation remains the hard blocker — public core cannot perform the full restoration pipeline, and validation honestly records that as SKIP/absent rather than pass.
- Benchmarking may proceed only as owner-approved private evidence work; it is not production clearance.

### CUDA/cuDNN

- Wheel redistribution inside a public binary still requires counsel/terms review before any public binary redistribution. Unchanged, unresolved.

## VI. Binary track status (Phase 7)

| Candidate | Status |
|---|---|
| `core-win64-20261206T235440Z` (fresh) | Built this session (41,816 files / 10.35 GiB uncompressed); release validation **10/10 PASSED**. Next: structural recheck, core-degradation verification, finalize/archive/checksum/inventory — then explicit maintainer authorization. **Not promoted.** |
| `core-win64-20261206T042428Z` | Superseded by the fresh candidate. |
| `portable-win64-20261205T212223Z` | Unchanged; not re-qualified. |
| `portable-win64-20261205T084431Z` (Golden Master) | **Untouched.** Immutable. |
| `RELEASE/` (owner live installation) | **Untouched.** |

Note: the core build machine-local config points at an external input tree that is stale/incomplete; the build was correctly produced with CLI overrides against the canonical vendored tree (verified byte-identical). The owner may wish to update or delete `packaging/portable-build.config.json` locally — it is machine-private and never exported. A packaging discrepancy was also found: the candidate tree picked up the VOXTRIX add-on payload from the dev staging tree (`voxtrix/` with addon manifest), unlike the Dec 6 04:24 candidate; validation therefore required `--skip-voice`. Whether the core should ship the voice payload is a packaging decision for the maintainer (the payload contains no weights).

## VII. Publication commands (exact)

The repository is prepared at `artifacts/publication/FLUXFORM` inside the workspace, on branch `main`; `<path-to-checkout>` below means the workspace root on the maintainer machine.

```powershell
# 1. Create the private remote (choose one):
#    a) install GitHub CLI, then:
gh auth login
cd <path-to-checkout>\artifacts\publication\FLUXFORM
gh repo create FLUXFORM --private --source . --push
#    b) or create an empty private repo named FLUXFORM on github.com, then:
cd <path-to-checkout>\artifacts\publication\FLUXFORM
git remote add origin https://github.com/<owner>/FLUXFORM.git
git push -u origin main

# 2. Tag the inaugural release candidate:
git tag -a v0.4.0-rc1 -m "FLUXFORM PORTAL 0.4.0-rc1 — inaugural source publication"
git push origin v0.4.0-rc1
```

Repository metadata suggestions — description: *"FLUXFORM PORTAL — real-time identity studio (0.4.0-rc1)"*; website: `https://deffy.me` (or the FLUXFORM.LIVE URL at maintainer discretion); topics: `real-time`, `face-swap`, `identity`, `windows`, `python`, `csharp`, `onnx`, `virtual-camera`. **Making the repository public is a separate explicit decision.**

## VIII. Change inventory

**New files:** `packaging/privacy_markers.py` (shared private-marker logic) · `tests/dot_test_shim.py` (GPEN-free test import shim) · `docs/screenshots/README.md` + 14 curated PNG captures (current 0.4.0-rc1 imagery) · `.github/ISSUE_TEMPLATE/bug_report.md` · `.github/ISSUE_TEMPLATE/feature_request.md` · `.github/ISSUE_TEMPLATE/config.yml` · `.github/PULL_REQUEST_TEMPLATE.md` · `FLUX-LIBERATION-II-REPORT.md` (this file).

**Modified files:** `packaging/stage_publication.py` (boundary hardening) · `packaging/release_inventory.py` (marker-safe inventory) · `README.md` (current screenshots, capture provenance, corrected split-comparison behavior, licensing precision) · `README.txt` (VOXTRIX packaging truth) · `THIRD_PARTY_NOTICES` + `THIRD-PARTY.txt` (version + Apache-2.0 scope correction) · `SECURITY.md` (split-output wording) · `CONTRIBUTING.md` (validation guidance) · `BUILDING.md` (interpreter guidance) · `docs/README.md` (index) · `docs/DEPENDENCY-ELIGIBILITY.md` (artifact status) · `docs/voxtrix/LICENSE-AUDIT.md` (byte-identification evidence) · `engine/heartlink.py` (comment-only correctness fix) · `tests/verify_registry.py`, `tests/verify_roi_compositor.py`, `tests/verify_nulltrix.py`, `tests/benchmark_parity.py` (export-tree compatibility).

**Protected artifacts untouched:** Golden Master, `RELEASE/`, all user identities/voices/settings, vendored pinned bytes (byte-exactness proven through git round-trip).

## IX. Owner action register — smallest remaining decision set

1. **OD-PUB-1:** Authorize private-repo creation + push (commands in Section VII) — authentication is inherently yours.
2. **OD-PUB-2:** Decide whether/when the repository goes public.
3. **OD-CORE-1:** Authorize finalization + promotion of `core-win64-20261206T235440Z` (validation already green); decide whether the checkpoint-free core should include the VOXTRIX add-on payload.
4. **OD-VOX-1:** Decide ContentVec/RMVPE weight posture — license-confirmed bundling vs. user-acquire-per-GETTING-MODELS (artifact identity is now proven; this is purely a licensing decision, optionally with counsel).
5. **OD-REST-1:** Decide restoration successor direction (acquire rights, accept restoration-absent public core, or fund clean-room successor) — unchanged from prior register.
6. **OD-CUDA-1:** CUDA/cuDNN redistribution terms review before any public binary release.
7. **OD-NC-1:** Non-commercial posture enforcement for SimSwap/NVIDIA-derived components in any binary distribution.

Everything else actionable was performed autonomously.

## X. Known limitations of this report

- `verify_registry.py` re-run inside `export-final` fails environmentally because no portable build tree exists inside the export (`dist/PORTABLE` assumption); the identical content passes 257/257 in `export-test` where a build exists. Not a product regression.
- `docs/GITHUB-SETUP.md` and the CI workflow were reviewed for consistency with the hardened staging flow in prior passes but deserve one final read-through by the maintainer after first push.
- Screenshot set is curated and honest but partial: capture-space imagery depends on replay fixtures by design; no human photography was used anywhere.

---

**REALITY IS EDITABLE.** — FLUX//GENESIS, LIBERATION II, PYAH.
