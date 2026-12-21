# SANCTUM — Owner Decisions Register

Engineering defaults were applied per the directive baseline. Items below need
explicit owner resolution; nothing here has been externally acted upon.

## Resolved by baseline or CONTINUUM implementation

| Decision | Applied as |
|---|---|
| First-party license | Apache-2.0 (LICENSE staged since LIBERATION) |
| Distribution model | modular user-acquired restricted dependencies — implemented as FLUX//NEXUS |
| Restricted checkpoints | excluded from all FLUXFORM-hosted packages — enforced by `--core` builds and NEXUS import |
| Privacy residues | sanitize — executed via PURIFICATION_MIGRATION.json |
| Golden Master | preserved immutable, `PRIVATE_REFERENCE` |
| Monetization | free software; no accounts, no subscriptions, no telemetry anywhere in implementation |
| GPEN public redistribution | rejected: permission-required GPEN restoration glue/model implementation is excluded from publication and public-core binaries |
| RetinaFace implementation boundary | retained as a separately classified `gpen/retinaface/` subtree; not treated as GPEN restoration code |
| Restoration absence behavior | explicit degraded SimSwap-only mode approved only when the restoration implementation is absent from the public core; present-but-incomplete providers remain fail-closed |
| Core candidate evidence | `core-win64-20261206T042428Z` passed 10/10 public-core validation steps; inference steps were explicitly skipped, not fabricated |

## v1.0.1 public launch — owner decisions (2026-12-08)

Decisions taken by the owner in the FLUXFORM.LIVE launch-update thread. They
resolve or supersede the numbered items referenced below.

| Question | Owner decision |
|---|---|
| Publish the checkpoint-free public core now? | **Publish.** v1.0.1 source public at `github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice`; base archive download activated. |
| Publish despite unresolved CUDA/cuDNN redistribution counsel review? | **Yes, publish anyway.** Owner accepts responsibility — an owner risk decision, not legal/engineering clearance; public materials must disclose rather than hide it. |
| Publish the VOXTRIX add-on despite incomplete validation? | **Yes, publish anyway**, as a clearly labelled public preview. |
| Download channel | GitHub Release `v1.0.1` multipart assets (owner-created release; `gh` was unavailable locally). |
| Presentation | Both packages labelled public preview; checkpoint-free limitation prominent on the website. |
| Operations boundary in that thread | Local preparation only — no push, no production deployment. |

Engineering record note: these decisions resolve *publication timing* (item 3),
*CUDA redistribution* (item 4 — as owner risk acceptance, not counsel review)
and *ContentVec bundling sign-off* (item 5). The underlying license facts are
unchanged: the combined work remains mixed-license/non-commercial in posture,
and nothing here may be represented as legal clearance.

## Requiring owner decision

1. **Restoration successor candidate acquisition** — the benchmark/capture
   harness foundation is implemented and initial rights review is recorded,
   but no successor candidate code or weights have been acquired. Approve isolated
   Phase 4 acquisition and bakeoff work. RestoreFormer++/VQFR are benchmark
   candidates; all pretrained weights remain production-blocked pending rights
   resolution. No candidate is preselected. GFPGAN requires
   license-exception review; RestoreFormer++/VQFR require weights, latency,
   temporal stability, identity preservation, and memory qualification. Any
   production integration remains blocked until a candidate passes pre-registered
   gates and the owner approves the tradeoff.

   **CHRONOTRIX addition 2026-12-11:** PGTFormer is now documented as the
   leading *technical* offline temporal-restoration candidate in
   `chronotrix/PGTFORMER-CANDIDATE.md`, but it is not preselected and is not
   acquisition-eligible on current evidence. Its implementation is non-commercial
   only; the Hugging Face checkpoint lacks a separate authoritative weights
   grant; and VFHQ training-data terms are non-commercial research only with
   original-owner copyright and derived-data restrictions. Acquiring even the
   hash-pinned benchmark copy requires the same explicit owner approval as any
   other successor candidate. Approval would authorize isolated measurement only,
   never production integration or redistribution.

   **OWNER DECISION 2026-12-11:** the owner explicitly approved acquiring the
   hash-pinned PGTFormer implementation files and checkpoint solely for isolated
   local non-commercial benchmarking. The approval is limited to exact pinned
   bytes in `artifacts/chronotrix/pgtformer-benchmark/`, isolated overlay/runtime
   work, compatibility smoke tests, and matched-clip measurement. It does not
   authorize production integration, redistribution, public-core inclusion,
   commercial use, public claims, or relaxation of the weights/VFHQ rights
   blockers.

2. **Restoration-absent product behavior** — **RESOLVED 2026-12-09 for the
   public core:** the owner approved transformation without neural restoration
   only as an explicitly labelled degraded SimSwap-only mode. The user must be
   told why restoration is unavailable and how full quality can be restored.
   A present-but-incomplete restoration provider remains fail-closed; this
   decision covers the public-core implementation-absent boundary, not silent
   degradation of a configured provider.

   **SUPERSEDED-AND-EXTENDED 2026-12-09 (v1.0.5, owner-approved "Option A"):**
   first-run setup now acquires the pristine upstream GPEN restoration
   implementation files (sensity-ai/dot, pinned commit 64cb9db6) plus the
   author's published GPEN-BFR-256/RetinaFace-R50 weights on the user's behalf,
   hash-verified per file — the same USER_ACQUIRED trust model as the SimSwap
   checkpoints. FLUXFORM never redistributes the restricted artifacts; the
   public core ships only the FLUXFORM-owned runtime adaptation layer
   (`dot/restoration/gpen_upstream.py`) which re-applies the FLUXTRIX CUDA-graph
   and lazy-detector extensions as subclasses over the user-acquired classes.
   The previously patched private copies of the 12 restricted files were
   migrated to pristine upstream bytes in every tree so public and private
   installs run one identical configuration. Degraded SimSwap-only mode remains
   the honest fallback when setup is skipped or incomplete.
3. **Publication timing** — **RESOLVED 2026-12-08: publish now** (see the
   launch-decisions table above). Original text: the export is now mechanically
   clean with respect to the GPEN restoration implementation boundary, but the
   combined source still contains non-commercial SimSwap/NVIDIA-derived
   material and the public core cannot perform full transformation.
4. **CUDA redistribution** — **RESOLVED 2026-12-08 as owner risk acceptance
   (publish anyway); counsel review never performed.** Original text: counsel
   review of NVIDIA EULA for wheel-bundled CUDA in the portable runtime;
   fallback is installer-time pip provisioning.
5. **ContentVec bundling** — **RESOLVED 2026-12-08: signed off by owner
   publication of the v1.0.1 add-on.** Original text: artifact identity is
   proven; decide whether to sign off MIT-with-attribution ContentVec
   redistribution. RMVPE is handled by non-redistribution plus pinned user
   download, and the deffy starter voice is owner-attested.
6. **Non-commercial posture of the distribution** — SimSwap/ArcFace user-acquired
   checkpoints are non-commercial artifacts. The application must never be sold
   or bundled in a commercial offering while those dependencies are in use.
   Confirm the free-software-non-commercial-use positioning in public messaging.
7. **Brand approval** — FLUXFORM/CORRUPTURE™ usage in the public README.
8. **External operations** — `gh repo create`, visibility flips, release uploads,
   FLUXFORM.LIVE activation, owner live-install updates: all require explicit
   per-act authorization.
