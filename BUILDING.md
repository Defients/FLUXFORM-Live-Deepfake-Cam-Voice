# Building and Validating FLUXFORM Portable

The complete pipeline from source inputs to a validated release candidate.
Everything is explicit: there are no machine-local fallback defaults anywhere.

## Prerequisites

| Requirement | Notes |
|---|---|
| Windows x64 | .NET Framework 4.x `csc.exe` (inbox, no install needed) |
| Python 3.10+ on PATH as `py` | host tooling only — never shipped |
| Build inputs | see `packaging/portable-build.config.example.json`: a private Python 3.8/CUDA runtime tree, the audited DOT source snapshot, the five pinned model checkpoints, the FLUXREFINE RC3 overlay. Checkpoint acquisition: `docs/GETTING-MODELS.md` |

## Version truth

`src/Assembly.cs` `AssemblyInformationalVersion` is the single source of truth
(currently `2.0.0-rc.1`). The portable build **fails in preflight** if it drifts
from `src/Portal.cs`'s display constant or the `README.txt` header. When bumping
the version, edit all three together; the guard exists so you cannot forget.

## Pipeline

```
1. Build the GUI staging tree
     powershell -File Build.ps1
   Produces dist\HEARTLINK\FLUXFORM (exe + engine + profiles + official brand assets).
   The root ff-icon.png, ff-icon_bg.png and generated ff-icon.ico are required:
   they are embedded into the executable and copied into assets\.

2. Configure inputs (once per machine)
     copy packaging\portable-build.config.example.json packaging\portable-build.config.json
     edit paths; config file is machine-local, do not redistribute

3. Build a candidate
     py packaging\build_portable.py --no-zip        # add zip by omitting --no-zip
   Fails fast with aggregated errors if any input is missing, any model pin
   mismatches, or version truth has drifted. Emits:
     artifacts/candidates/<build_id>/candidate.json
     artifacts/candidates/<build_id>/FLUXFORM/           (the portable tree)
   with build-input provenance and a hash-pinned file manifest inside.
   Existing destinations are refused; nothing is ever overwritten silently.

4. Validate the candidate (full matrix, ~7-8 minutes, uses the GPU)
     py tests\validate_release.py --candidate artifacts/candidates/<build_id> --reference-dot C:\path\to\dot-reference
   14 steps: the real SimSwap/GPEN pipeline proof first — which also stamps
   build-scoped inference evidence into the tree — then structural portable
   validation, registry/SHM/ROI verifiers, all GUI test modes, and the
   COSMETRIX proofs. Running the inference proof first is deliberate: the
   structural probe honestly requires build-scoped inference evidence, and the
   proof is re-run inside the same validation window so the release gate's
   freshness check still passes. Writes release-validation.json into the
   candidate root and updates candidate.json.
   `--reference-dot` supplies FLUXFORM_DOT_ROOT to the GUI steps — the alpha3
   UNLEASHED-import case needs an audited reference DOT checkout (the
   FLUXFORM_DOT_ROOT environment variable is honored as a fallback).
   For the combined base+voice matrix against cleanly extracted archives, add
   --voice-model/--voice-index (authorized local RVC fixtures) and
   --record-combined artifacts/candidates/<build_id> so the release gate's
   release_combined evidence is recorded in candidate.json.

5. Promote through the release gate
     py packaging\release_gate.py --candidate artifacts/candidates/<build_id>
   Re-verifies all evidence fresh (including a full structural revalidation of
   the tree right now) and writes status: validated — or refuses with reasons.
```

## Naming and artifact conventions

- **Build ids** (`portable-win64-<UTC timestamp>`) are the only artifact
  identity. Directory name, candidate.json, portable-build.json and the
  inference stamp must all agree — the gate enforces this.
- The canonical zip lives inside its candidate directory as
  `FLUXFORM-Portable-Win64.zip` and is named in candidate.json.
- Legacy ad-hoc zip suffixes (`_alpha`, `.pre-commercialix`) predate the
  pipeline and are grandfathered; do not create new ones.
- See `artifacts/RETENTION.md` for what may exist, where, and for how long.

## License boundary

`THIRD-PARTY.txt` documents that upstream checkpoint redistribution rights are
unresolved. The pipeline validates and stamps artifacts; it does not confer
distribution rights. These builds are private and non-commercial. The
per-artifact status lives in `docs/DEPENDENCY-ELIGIBILITY.md`.

## Publication export

`py -3.12 -B packaging/stage_publication.py --dest artifacts/publication/FLUXFORM`
assembles the allowlisted GitHub-ready source tree (vendored sources minus
checkpoints, docs, CI) and refuses on any boundary violation; `--verify`
re-checks an existing export. See `docs/GITHUB-SETUP.md`.

## Bootstrap installers

FLUXFORM can be packaged as small network-bootstrapped installers. The NSIS
installer and WiX Burn bootstrapper are thin wrappers around the shared
`FLUXFORM.Acquisition.exe` engine; they do not embed the multi-GiB runtime.
Build them after the release archives/parts exist:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File packaging\installer\Build-NSIS.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File packaging\installer\Build-WixBundle.ps1
```

Outputs are written under `dist/installer` with SHA-256 sidecars. The pinned
portable NSIS/WiX build tools are acquired automatically under
`dist/build-tools`; machine-wide installation of either toolchain is not
required. Generate and publish the matching acquisition manifest as described
in `packaging/INSTALLER.md`, then validate with:

```bash
./runtime/python.exe -B tests/verify_acquisition.py
./runtime/python.exe -B tests/verify_installer_packaging.py --require-artifacts
```

The installer bootstrapper is small; the complete core+voice installation is
not. It still downloads roughly 6.59 GiB compressed and needs more than 17 GiB
of temporary peak free space before cache cleanup.
