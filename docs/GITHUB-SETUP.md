# Publishing FLUXFORM to GitHub

Exact procedure for uploading this repository and operating releases.

> **Status 2026-12-08:** the repository exists at
> `https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice` with v1.0.1
> source and owner-created release assets. Sections 1-3 are kept as the exact
> refresh procedure for future exports; the website link-up (section 5) is
> done for v1.0.1.

## 1. Stage the publication export (from the private working tree)

```powershell
py -3.12 -B packaging/stage_publication.py --dest artifacts/publication/FLUXFORM
```

This assembles the allowlisted source tree, synthesizes repo-only files
(`.gitignore`, model-directory READMEs), rewrites machine-local paths in
documentation, and refuses to finish if any private marker or restricted
file type survives. Review the export:

```powershell
py -3.12 -B packaging/stage_publication.py --verify artifacts/publication/FLUXFORM
```

## 2. Create the repository

Recommended: **start private**, flip public after the source-publication
checklist below is signed off.

```powershell
cd artifacts/publication/FLUXFORM
git init -b main
git add -A
git commit -m "FLUXFORM PORTAL 1.0.0 source publication"
```

Create the GitHub repo (web UI or `gh`):

```powershell
gh repo create FLUXFORM --private --source . --remote origin --push
# or: git remote add origin https://github.com/<owner>/FLUXFORM.git && git push -u origin main
```

Suggested repository metadata:

- **Description:** Local-first real-time identity studio for Windows — REALITY IS EDITABLE.
- **Topics:** `windows`, `winforms`, `python`, `rust`, `real-time`, `face-swap`, `voice-conversion`, `local-first`, `portable`
- **Website:** https://fluxform.live

## 3. Source-publication checklist (owner sign-off)

- [ ] License decision confirmed (Apache-2.0 is staged; MIT is the fallback option — see report)
- [ ] Brand assets approved for publication (`ff-icon.*`, screenshots)
- [ ] `git ls-files` reviewed — no `saved_models/` weights, no `assets/*.bin|*.pt`, no `runtime*/`, no `faces/`/`settings/`/`diagnostics/`, no `portable-build.config.json`, no `FLUXFORM.LIVE/`
- [ ] Sensitive-marker scan clean (`stage_publication.py --verify`)
- [ ] Visibility: private → public only when everything above is checked

## 4. Releases

Binary releases stay **manual and gated**:

```powershell
py -3.12 -B packaging/build_portable.py            # build candidate
py -3.12 -B tests/validate_release.py --candidate artifacts/candidates/<id>
py -3.12 -B packaging/release_gate.py --candidate artifacts/candidates/<id>
py -3.12 -B packaging/release_inventory.py --candidate artifacts/candidates/<id>
```

Then upload `FLUXFORM-Portable-Win64.zip.part*` (or the unsplit zip),
`SHA256SUMS.txt`, `release-inventory.json`, the validation verdict and
notices. Do not publish an archive whose license scan flags
`replacement-required` checkpoints — see docs/DEPENDENCY-ELIGIBILITY.md.

GPU-dependent validation runs on an authorized self-hosted Windows+NVIDIA
runner or locally; GitHub-hosted CI covers everything that doesn't need a
GPU (see `.github/workflows/`).

## 5. Website link-up (FLUXFORM.LIVE)

Done for v1.0.1 (2026-12-08): the website links the public source repository
and renders exact multipart download URLs plus checksums for the base core
and VOXTRIX add-on as public previews. For future releases, update
`FLUXFORM.LIVE/src/config/release.ts` with exact bytes/SHA-256 metadata only —
never wire unapproved or fictional links. The website keeps its own hosting.
