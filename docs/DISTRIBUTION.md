# FLUXFORM Distribution Architecture

How FLUXFORM is separated for publication, and how releases work.

## The eight-layer separation

| # | Layer | Where it lives | Public? |
|---|---|---|---|
| 1 | FLUXFORM application source (`src/`, `engine/`, `voxtrix/`, `packaging/`, `tests/`, docs) | this repository | yes — Apache-2.0 |
| 2 | Redistributable vendored source (DOT BSD-3, RC3, RVC MIT, opus BSD) | `vendor/`, `voxtrix/` in this repo | yes — upstream licenses retained |
| 3 | Runtime dependencies (Python, CUDA/PyTorch wheels, MediaPipe assets) | portable build input; user/CI-provided | acquired, not committed |
| 4 | Model checkpoints (SimSwap/ArcFace/BiSeNet/GPEN/RetinaFace, `rmvpe.pt`) | `vendor/dot/saved_models/`, `voxtrix/worker/rvc_core/assets/` — hash-verified | user-acquired, never distributed |
| 5 | Optional components (VOXTRIX add-on payload: code/runtime, ContentVec and the designated owner-attested deffy starter voice) | separate archive + install | owner-authorized public preview since v1.0.1 |
| 6 | User data (identities, faces, voice models, profiles, settings) | app-created local folders | private, never shipped |
| 7 | Generated distributions (portable archives, multipart assets) | `artifacts/candidates/` | releases only via the gate |
| 8 | Private dev artifacts (`recovery/`, `audit-out/`, `diagnostics/`, machine config) | working tree only | never published |

`packaging/stage_publication.py` enforces this boundary mechanically: the
GitHub export is assembled from an explicit allowlist and scanned for
machine paths, private markers and restricted file types before it can be
committed.

## Release artifacts

| Asset | Contents |
|---|---|
| `FLUXFORM-Portable-Win64.zip` | checkpoint-free core portable tree (GUI + embedded runtime + vendor source/config payload); visual checkpoints are user-acquired and not included |
| `FLUXFORM-VOXTRIX-Addon-Win64.zip` | optional voice runtime layered onto the base tree |
| `*.zip.partNNN` + `*.zip.parts.json` | multipart assets when an archive exceeds the GitHub 2 GiB per-asset limit |
| `SHA256SUMS.txt` | checksums for every published asset |
| `release-inventory.json` | privacy/licensing evidence scan of the exact archives |
| `release-validation*.json` | full validation transcript verdict |
| THIRD_PARTY_NOTICES + SBOM | attribution + dependency inventory |

### Multipart assembly

GitHub Releases caps individual assets at 2 GiB. Larger archives are split
at 1.9 GiB boundaries with a `parts.json` manifest:

```powershell
# Windows
cmd /c copy /b FLUXFORM-Portable-Win64.zip.part001+FLUXFORM-Portable-Win64.zip.part002 FLUXFORM-Portable-Win64.zip

# Verified assembly (checks every part's hash and the final archive hash)
py packaging/assemble_release_asset.py --manifest FLUXFORM-Portable-Win64.zip.parts.json --output FLUXFORM-Portable-Win64.zip
```

## Release gates

Promotion is never a script flag someone forgot to set. A candidate must
pass, in order:

1. **Build** — `packaging/build_portable.py` from explicit, provenance-
   recorded inputs (`packaging/portable-build.config.json`, never committed).
2. **Validation** — `tests/validate_release.py` mode-appropriate matrix
   (real inference proof for full private candidates; explicit skipped
   inference evidence plus checkpoint-free degradation proof for public-core
   candidates; structural probe, registry/SHM/ROI verifiers, GUI harnesses,
   COSMETRIX proofs, packaged voice chain when the add-on is installed).
3. **Release gate** — `packaging/release_gate.py` re-verifies evidence fresh
   (inference stamp inside the validation window for full candidates, archive
   hashes, voice evidence where applicable) and runs a structural recheck of
   the tree *right now*.
4. **License gate** — `packaging/release_inventory.py` scans the actual
   archives for private data, machine paths and restricted components.
5. **Owner authorization** — a human publishes. No automated workflow may
   publish an unvalidated or ineligible release.

Current status (2026-12-08): the owner has authorized public distribution of
the v1.0.1 checkpoint-free core and VOXTRIX add-on as **public previews** on
GitHub Release `v1.0.1` (`github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice`).
Visual checkpoint redistribution is unchanged (user-acquired, never bundled)
and the CUDA/cuDNN redistribution review remains unresolved as a counsel
matter — the owner accepted that risk explicitly, which is not legal
clearance. Both archives are unsigned; verify the published SHA-256 sums.
RMVPE is not bundled — it is a pinned, hash-verified, user-initiated runtime
download — and the deffy starter voice is owner-attested. VOXTRIX
hardware/end-to-end validation remains incomplete. See
DEPENDENCY-ELIGIBILITY.md and docs/sanctum/OWNER_DECISIONS.md.

## Optimizations already in the pipeline

- Evidence-based runtime pruning (`build_portable.py` prune/exclude lists)
- Lazy alternate-engine imports so unused DOT engines don't drag `dlib`,
  `numba`, `llvmlite` into the production import graph
- VOXTRIX shipped as a separate add-on so base installs stay lean
- Multipart splitting + verified reassembly for >2 GiB assets


## CONTINUUM public-core note

The public source artifact is a modular core, not a full permissive pipeline:
GPEN restoration glue/model implementation is excluded because upstream grants no license; the separately classified RetinaFace implementation subtree is retained. SimSwap/NVIDIA-derived components remain non-commercial restricted. Publication
and binary activation therefore remain owner/legal decisions even when the
mechanical export gate passes.
