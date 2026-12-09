# FLUXFORM agent notes

## Build

```powershell
powershell.exe -ExecutionPolicy Bypass -File ./Build.ps1
```

Build output is staged at `dist/HEARTLINK/FLUXFORM/FLUXFORM.exe` and the same build copies the Python worker files into `dist/HEARTLINK/FLUXFORM/engine/`.

## Validation

Pass absolute Windows paths to the GUI validation modes. The worker process uses the portable tree as its working directory, so relative `dist/...` source paths are resolved again beneath that tree and can fail with misleading missing-file errors.

Representative commands from the repository root:

```bash
root=$(pwd -W)
./dist/HEARTLINK/FLUXFORM/FLUXFORM.exe --test \
  "$root/runtime/python.exe" \
  "$root/dist/HEARTLINK/FLUXFORM/vendor/dot/src/dot" \
  "$root/tests/generated/test.json"

./dist/HEARTLINK/FLUXFORM/FLUXFORM.exe --alpha2-test \
  "$root/runtime/python.exe" \
  "$root/dist/HEARTLINK/FLUXFORM/vendor/dot/src/dot" \
  "$root/dist/HEARTLINK/FLUXFORM/vendor/fluxrefine/rc3" \
  "$root/tests/replay_worker.py" \
  "$root/tests/generated/art0.png" \
  "$root/tests/generated/art1.png" \
  "$root/tests/generated/alpha2-test.json"
```

The focused identity/avatar visual-transition regression uses the same
eight-argument form with `--identity-transition-test` and a result path such as
`tests/generated/identity-transition-test.json`. It validates the blurred hold,
crossfade completion, rejection persistence, recovery, and explicit-stop black
fail-closed behavior without first depending on the broader alpha2 freshness
phases.

The heavier 720p60 scheduler/compositor regression uses the same eight-argument form with `--beta-test` and a different result JSON path.

PRISMATIX IV evidence harnesses (same eight-argument form unless noted):

- `--studio-tour … <out-dir>`: drives one complete Studio session through the
  normal controls on replay input — camera selection, face source, start,
  verified preview, edit-look edits, clean output, identity switch
  accepted/rejected, face loss, reconnecting, recovery, explicit stop with
  output open, camera loss, anatomy/live transitions — capturing the real
  window with PrintWindow into `<out-dir>/studio-tour.json` + PNGs.
- `--visual-audit <out-dir> <WxH>`: offline compositions for every destination
  and editor. `FLUXFORM_UI_SCALE=1.25|1.5` adds a labelled simulated-DPI
  layout factor on 100% displays (recorded as `scale_simulated` in the
  manifest). `--spectrix-audit <out-dir> <WxH>` validates the anatomy mapping.
- `--voice-test <model-path-or-empty> <result-json>`: voice chain validation;
  set `FLUXFORM_VOXTRIX_ROOT` to the add-on tree when running from a build
  without the optional voice runtime. The verdict is the JSON `status` field —
  the process exit code is 0 either way. A cold first load (freshly written
  tree, AV scanning, cold CUDA init) legitimately takes several minutes before
  `neural_ready`; the host kills workers only on proof of death (heartbeat
  stop, exit, error status), never for slowness, so harness deadlines are
  generous by design. Worker stdout/stderr lands in
  `%TEMP%\voxtrix\link_<pid>_<ms>.process.log` unbuffered.
- `--resonance-test <result-json>`: acoustic-contract and voice-surface check.
  It round-trips schema v1/v3 identities in an isolated state root, rejects raw
  program bypass, and when `voxtrix-host.exe` is built runs an acoustic-only
  synthetic session (no Python worker, no microphone, no remote client).
  Screenshots beside the JSON are in-process `DrawToBitmap` evidence.

Protocol/unit validation:

```bash
PYTHONPATH=engine ./runtime/python.exe tests/verify_shm_protocol.py \
  --json tests/generated/verify-shm-protocol.json

./runtime/python.exe -B tests/verify_inference_stamp.py
```

`verify_inference_stamp.py` uses a synthetic tree to pin artifact-bound
inference-evidence behavior: schema v1 build-only stamps are invalid in
packaged trees, while development staging without package provenance keeps the
legacy lightweight behavior; executables, runtime/python.exe, direct engine
payloads or the packaged file manifest changing after validation must force a
fresh probe. It also pins the
release-builder invariant that inherited diagnostics are stripped before the
release diagnostics folder is recreated.

Lightweight deterministic GUI validation (no camera, engine, GPU or replay
fixtures; runs in seconds):

```bash
root=$(pwd -W)
./dist/HEARTLINK/FLUXFORM/FLUXFORM.exe --authoring-test   "$root/tests/generated/authoring-test.json"
```

`--authoring-test <result-json>` validates the refinement-authoring state
machine in-process: the atomic refinement master switch (both masters move as
one undoable edit), subsystem preset apply/detect/Custom degradation with
single-step undo, scalar fluxshadow/color-match presets, the COSMETRIX
saved-look library round trip in `settings/looks`, the floating notice overlay's
no-reflow/no-control-overlap Studio geometry, compact sheet Close controls inset
from the rounded corner with a caption that fits, split-comparison pairing,
compositing, live drag propagation, drag bounds, mirror behavior and
stale-reference rejection, interface-motion mode-completion behavior, the
voice-model library (MRU ordering/dedupe/cap, strict `voice_model_history`
preference round trip and legacy seeding, five-row picker geometry with the
non-committing gear accessory, and the guarded real `.pth` rename with
identity-reference migration), first-run model-setup Windows command-line
quoting (a probe execution must preserve spaces, a trailing-backslash install
root and the status path), and
FLUX//DIRECTOR cue
assignment/preference persistence/activation refusal behavior without a camera
or engine. Director coverage includes the collapsed-by-default cue rail's
layout reclamation, focus transfer, `director_cues_expanded` round trip and
cue activation while hidden. Voice tuning coverage includes the
Simple/Advanced detail split, bottom-reachability of the scroll surface
(content height must own every arranged row) and the collapsed-by-default
presence bar's compact row and expansion. `tests/verify_prismatix.py` pins the static
architectural invariants for the same surface (region preset rows, execution
switches, DERMATRIX placement in the Skin region, saved-look library,
Director cue routing and dead-code elimination); `tests/verify_spectrix.py`
covers the anatomy companion registry.

Identity state isolation: any `--` harness mode redirects identity state into a
temporary tree (`FLUXFORM_IDENTITY_STATE_ROOT` overrides it). The consumer
portable tree is never written by harnesses. `--visual-audit` takes its
developer fixtures from `FLUXFORM_FIXTURE_DIR`, e.g. `FLUXFORM_FIXTURE_DIR="$root/tests/generated"`.

FLUX//GENESIS portraits: source of truth is `src/Resources/genesis/`; `Build.ps1`
copies them to `assets/identities/genesis/`. `--authoring-test` covers seeding,
idempotence, deletion respect and restoration. Per-portrait face-source
qualification: `./runtime/python.exe -B tests/verify_heartlink.py --source … --rc3 … --avatar src/Resources/genesis/GENESIS-<NAME>.png --target tests/generated/art1.png`.

## Publication

```bash
py -3.12 -B packaging/stage_publication.py --dest artifacts/publication/FLUXFORM
py -3.12 -B packaging/stage_publication.py --verify artifacts/publication/FLUXFORM
```

The export is allowlist-driven: private dirs (`faces/`, `settings/`,
`diagnostics/`, `recovery/`, `audit-out/`, `RELEASE/`, `artifacts/`, `dist/`,
`FLUXFORM.LIVE/`), runtime trees (`runtime/`, `voxtrix/runtime-dev/`,
`voxtrix/native/target/`), checkpoints (`vendor/dot/saved_models/`,
`rvc_core/assets/*.bin|*.pt`) and `packaging/portable-build.config.json` can
never be staged. Machine-local paths in docs are rewritten to placeholders.
`vendor/**` and `voxtrix/**` carry `-text` in `.gitattributes` — hash-pinned
files must round-trip byte-exact.

DERMATRIX validation uses the deterministic renderer test plus the real-pipeline command-path proof:

```bash
./runtime/python.exe -B tests/verify_cosmetrix.py
./runtime/python.exe -B tests/verify_dermatrix_integration.py \
  --source vendor/dot/src/dot \
  --rc3 vendor/fluxrefine/rc3 \
  --avatar tests/generated/art0.png \
  --target tests/generated/art1.png
```

## SANCTUM additions

- `engine/dependencies.py` / `src/Dependencies.cs` are paired dependency manifests (Python authoritative for worker, C# for GUI) — keep pins in sync.
- Checkpoint-free core candidate: `py -3.12 packaging/build_portable.py --core` (id prefix `core-win64-`, class `PUBLIC_CORE_CANDIDATE`).
- Builder v4+ preflights audited DOT/RC3 source pins (`source_hashes.json`, `update_hashes.json`, restricted GPEN when non-core) against the machine-local input trees BEFORE copying — runtime staging re-verifies the same pins on every user launch, so a drifted input tree yields an artifact that fail-closes for everyone. If preflight fails, sync the diverging files byte-exact from the vendored repo copies (`vendor/dot/`, `vendor/fluxrefine/rc3/` are source of truth — watch LF/CRLF: `.bat` files in the vendored tree are LF, and a CRLF-converted input copy fails the pin). This exact failure cost a full build cycle in the v1.0.5 release (`run_omnitrix.bat`, 15 extra CR bytes).
- Pin sanitization ledger: `docs/sanctum/PURIFICATION_MIGRATION.json`; `packaging/sanitize_pins.py` is one-shot, do not re-run.
- `SOURCE_MANIFEST` constant lives in `engine/heartlink.py`, `engine/portable_runtime.py`, `tests/benchmark_parity.py` — migrate all three together.
- Golden Master `portable-win64-20261205T084431Z` is immutable: never modify, repackage, delete, or upload.
- `RELEASE/` in the project root is the owner's live installation. Update it from a validated candidate by replacing pure-content entries (`FLUXFORM.exe`, root docs, `engine/`, `vendor/`, `runtime/`, `repair/`, `assets/`, `voxtrix/` from the addon tree, `profiles/Neutral.json`) while NEVER touching user-controlled data: `settings/`, `identities/`, `faces/`, `recordings/`, `diagnostics/`, user profile JSONs, `voxtrix.backup-*`.

## FLUX//CONTINUUM restoration boundary

- `vendor/fluxrefine/rc3/source_hashes.json` covers the public DOT baseline plus the separately classified `gpen/retinaface/` implementation subtree.
- `vendor/fluxrefine/rc3/restricted_gpen_hashes.json` covers only GPEN restoration glue/model code (`align_faces.py`, `face_enhancement.py`, `face_model/`, and GPEN package glue). Do not treat all of `gpen/` as one rights artifact.
- Restricted-source verification is conditional on `face_enhancement.py` or `face_model/` being present; their absence in a public core is expected, not corruption.
- `GPEN_SOURCE_MANIFEST` also lives in `engine/heartlink.py`, `engine/portable_runtime.py`, and `tests/benchmark_parity.py`; migrate it together with `SOURCE_MANIFEST` and `UPDATE_MANIFEST`.
- Restoration-boundary regression: `PYTHONPATH=engine ./runtime/python.exe -B tests/verify_restoration_boundary.py --source vendor/dot/src/dot --rc3 vendor/fluxrefine/rc3`.
- Dependency mirror regression: `python tests/verify_dependency_sync.py`; rights schema regression: `python tests/verify_artifact_rights.py`.
- Public-core degradation regression: `python tests/verify_core_degradation.py --tree <portable-core-tree>`.
- Publication pinned integrity regression: `python tests/verify_publication_integrity.py artifacts/publication/FLUXFORM`.
- Core release validation intentionally skips inference-dependent steps and records them as skipped; do not use missing-checkpoint inference failures as evidence of a core regression.

## FLUX//CONTINUUM user-acquired restoration (2026-12-09, v1.0.5)

- The 12 restricted GPEN implementation files are now **pristine upstream bytes** (sensity-ai/dot, pinned commit `64cb9db61047b3e7566613960e94653581489c55`) in every tree — the historical FLUXFORM-patched fork is retired. `restricted_gpen_hashes.json` pins the upstream blob hashes.
- The FLUXTRIX extensions (CUDA graph, fp16, weight validation, lazy detector) live in the FLUXFORM-owned adaptation layer `vendor/fluxrefine/rc3/updates/src/dot/restoration/gpen_upstream.py`, applied at runtime by `provider.py:activate()` as subclasses/module bindings over the user-acquired classes. Never re-inline patches into the restricted files.
- `engine/first_run_setup.py` acquires the 12 source files + GPEN-BFR-256/RetinaFace-R50 weights on the user's behalf, all sha256-pinned; upstream weight URLs verified byte-identical (GPEN-BFR-256 `56ba6ed9…`, RetinaFace-R50 `6d1de9c2…`).
- Installer preservation: `vendor/dot/saved_models/` + the restricted gpen impl files survive upgrade/reinstall/uninstall (user-acquired, rmvpe precedent). `Acquisition.cs` `PreserveUserState`/`IsPreservedFile`/`IsFullyPreservedDirectory` must stay in sync with the restricted file layout.
- After editing any `rc3/updates/` file, regenerate `update_hashes.json` (walk updates tree minus `__pycache__`) and migrate the `UPDATE_MANIFEST` constant in `engine/heartlink.py` + `engine/portable_runtime.py` + `tests/benchmark_parity.py` together; `GPEN_SOURCE_MANIFEST` likewise when `restricted_gpen_hashes.json` changes.

## Restoration bakeoff evidence harness

- Fixture capture and backend benchmarking are isolated test tooling; production `engine/heartlink.py` must remain unmodified for capture. See `docs/sanctum/RESTORATION_BAKEOFF.md`.
- Capture uses `tests/verify_heartlink.py` with `FLUXFORM_RESTORATION_FIXTURE_DIR`; benchmark uses `./runtime/python.exe -B tests/benchmark_restoration.py`.
- Current adapters are only `gpen-legacy` and `none`; do not add successor adapters without rights/provenance review.

## LIBERATION II additions (2026-12-06)

- Inaugural publication repository: `artifacts/publication/FLUXFORM` (fresh history, branch `main`). The pre-inaugural tainted-history staging is preserved at `artifacts/publication/FLUXFORM-pre-inaugural-tainted-20261205` — do not resurrect it.
- `packaging/privacy_markers.py` is the single source of private-marker definitions; it assembles the owner account marker at runtime so tooling output never re-leaks it. `stage_publication.py` and `release_inventory.py` both consume it.
- The publication boundary also rejects: `identity-*.json` private-state files, images outside reviewed locations, unapproved media/model types, `voxtrix.backup-*`, and private markers in binaries. Run `--verify` on any tree before calling it publishable — it has caught real leaks in freshly written docs.
- Python validation must use the embedded `runtime/python.exe`; system `py -3.12` exists but lacks cv2/numpy. Tests needing GPEN-coupled modules use `tests/dot_test_shim.py` in the public core; genuinely GPEN-coupled pipeline sections SKIP by design there and must never be silently re-coupled.
- `tests/benchmark_parity.py` resolves DOT via `FLUXFORM_DOT_ROOT` or the vendored tree — never hardcode machine paths in tests (export rewriting turns them into non-functional placeholders).
- csc.exe output is not byte-deterministic (PE MVID); reproducible-build evidence is size + behavior, not hash equality. Current export builds: 8,013,824 bytes.
- VOXTRIX artifact identity is proven: `rmvpe.pt` is byte-identical to the upstream lj1995 mirror; `hubert_base/pytorch_model.bin` is a tensor-identical (213/213) transformers conversion of ContentVec `checkpoint_best_legacy_500.pt`. RMVPE is release-boundary `USER_ACQUIRED`: source/add-on payloads exclude the weight, while `voxtrix/worker/model_assets.py` and packaged `GET-VOXTRIX-MODELS.cmd` fetch the pinned upstream URL and verify bytes/SHA-256 before use.
- The sole bundled starter voice lives at `voxtrix/voices/deffy/{deffy.pth,deffy.index}` and is owner-attested for add-on redistribution. `packaging/build_voxtrix_addon.py` copies only that explicit allowlist into `voxtrix/voices/deffy/`; the GUI selects it only while `voice_model` is unset, and publication/source exports must continue to exclude the binary payload.
- Core candidate validation: `tests/validate_release.py --candidate <tree> --core --skip-voice` when the tree carries the voice payload but no authorized voice fixture. Core candidate `core-win64-20261206T235440Z` passed 10/10; it is NOT promoted — finalization requires explicit maintainer authorization.
- **v1.0.1 launch (2026-12-08)**: newer candidate `core-win64-20261208T012356Z` passed 11/11 applicable core steps + release gate and IS owner-authorized for public distribution as public preview, together with the VOXTRIX add-on (validation incomplete — owner accepted). Release: GitHub `v1.0.1` at `github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice` (multipart assets, unsigned). Owner decisions recorded in `docs/sanctum/OWNER_DECISIONS.md`; activation is a risk decision, NOT legal clearance — CUDA/cuDNN counsel review never performed. FLUXFORM.LIVE release manifest carries exact bytes/SHA-256 for both packages.
- GENESIS per-portrait real-pipeline qualification passed for all four portraits (2026-12-06); repeated "No face detected" lines in heartlink logs are expected occlusion-phase noise, not failures — verdict is the final JSON transcript plus absence of traceback.
- `FLUX-LIBERATION-II-REPORT.md` at the root is the consolidated release-readiness report and ships in the export.

## FLUX//NULLTRIX V additions (2026-12-07)

- Benchmark driver `tests/benchmark_nulltrix5.py`; variants `baseline`/`current`/`alias:base@spec_key=value` (e.g. `cur_ahead:current@overlap=ahead`). Frozen pre-V variant in `artifacts/nulltrix5/variants/baseline/`.
- **Only interleaved same-session A/B benchmark comparisons are valid on this machine** — background GPU load swings absolute fps up to 4x between sessions.
- Overlay line-ending trap: `option.py`/`fluxscope.py` are CRLF, `camera_utils.py` is LF; patch scripts must auto-detect. Never let `__pycache__` into `vendor/fluxrefine/rc3/updates/` — it corrupts the manifest.
- `DOT_FLUXCORE_OVERLAP=ahead` enables launch-ahead pipelining (worker spec `overlap`, `--overlap` CLI). `FLUXFORM_TEST_OVERLAP=ahead` enables it in verify_heartlink.
- mesofar-class profiles with `color_match != off` use the host GPEN route by design (`host_color_match` residency fallback), not a bug.
- SCH-02 GPEN launch-ahead: worker spec `gpen_ahead` (default `on` when overlap active) gates the speculative residency GPU front; validated exact within the intrinsic nondeterminism floor; +19.3%/+7.4% v2-over-v1 on ether/refinement at 1080p.
- `tests/verify_overlap_parity.py` is the exactness harness: replayed-packet serial/overlap/control comparison; strict byte equality is unachievable in this pipeline even serial-vs-serial (MediaPipe threading/CUDA atomics) — verdict is overlap-divergence <= control noise floor. rc=1 means "mismatch verdict", read the diff stats.
- Benchmark soaks require an exclusive machine — concurrent GPU work starves per-second telemetry rows and fails the active-row gate environmentally.
- Full report: `audits/NULLTRIX-V/REPORT.md`; state: `audits/NULLTRIX-V/CONTINUATION.md`.

## Bootstrap installer additions (2026-12-08)

- `packaging/installer/Acquisition.cs` is the single acquisition engine used by both installer families. Do not fork download/resume/hash/extraction/upgrade/uninstall logic into NSIS or WiX script.
- `AppDomain.CurrentDomain.BaseDirectory` ends in a backslash. GUI child-process command lines must use `Engine.Join` (or equivalent Windows argv escaping); naive `"` + path + `"` quoting corrupts trailing-backslash install roots.
- Build wrappers with `powershell.exe -NoProfile -ExecutionPolicy Bypass -File packaging\installer\Build-NSIS.ps1` and `packaging\installer\Build-WixBundle.ps1`. The scripts download pinned portable NSIS 3.13/WiX 3.14.1 tools into `dist/build-tools`; machine-wide installation is unnecessary.
- Generate release metadata with `packaging/build_acquisition_manifest.py`; see `packaging/INSTALLER.md` for exact release-upload ordering and hosting constraints.
- Validation: `./runtime/python.exe -B tests/verify_acquisition.py` plus `./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts` after building wrappers.
- BitTorrent is schema-reserved but intentionally not enabled: dependency target mismatch with the inbox .NET 4.0 toolchain, cache/privacy UX, and unresolved redistribution/provenance review must be settled first.

## Installer/torrent validation additions (2026-12-08)

- Installer regression commands:
  `./runtime/python.exe -B tests/verify_acquisition.py`
  `./runtime/python.exe -B tests/verify_torrent_sharing.py`
  `./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts`
- `tests/verify_torrent_sharing.py` is the authoritative deterministic torrent boundary test: metadata allowlist/determinism, web-seed hybrid install, quiet default-off behavior, manual loopback peer transfer with web seeds disabled, stop-file lifecycle, and uninstall cleanup.
- BitTorrent web-seed trap: MonoTorrent expands directory-style seeds as `<seed>/<torrent-name>/<file>` only for multi-file torrents; single-file torrents require exact file URLs. `build_acquisition_manifest.py` handles this deliberately.
- The custom WiX bundle uses `FluxformBootstrapper.cs` and requires the `wix.bootstrapper/host` section in `BootstrapperCore.config`; without it Burn fails before chain execution with `0x80070490`.

## Installer / INITIATRIX additions

- Acquisition/torrent validation: `./runtime/python.exe -B tests/verify_acquisition.py`, `./runtime/python.exe -B tests/verify_torrent_sharing.py`, `./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts`, and `./runtime/python.exe -B tests/verify_initiatrix.py`.
- INITIATRIX audit capture is real-window evidence, not a mockup: `FLUXFORM_INITIATRIX_AUDIT="$root/dist/initiatrix-audit" ./dist/installer/FLUXFORM-Bundle-1.0.1.exe`; set `FLUXFORM_INITIATRIX_NOANIM=1` for reduced-motion evidence.
- WiX v3 managed bootstrapper applications do not automatically honor `bal:Overridable`; `FluxformBootstrapper.cs` must parse `Command.GetCommandLineArgs()` for supported `Name=Value` variables. Git Bash can rewrite `/quiet`; use `MSYS2_ARG_CONV_EXCL='*'` or PowerShell for Burn command-line tests.
- `FluxformBootstrapper.cs` is UTF-8 with BOM and .NET Framework csc is encoding-sensitive. Do not let patch scripts turn C# `\n` escapes into literal newlines.
