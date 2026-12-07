# Contributing to FLUXFORM

Thanks for helping keep reality editable. This file covers the practical
workflow; the privacy invariants below are non-negotiable.

## Ground rules

- **Never commit** model checkpoints (`.pth`, `.pt`, `.tar`, `.bin`,
  `.onnx`, `.tflite`), embedded runtimes, personal face/voice references,
  user settings, or machine-local paths. `.gitignore` and
  `packaging/stage_publication.py` both enforce this — if a change defeats
  either, that's the bug.
- **Privacy invariants** (see `src/Engine.cs`, `docs/commercialix/`):
  raw camera frames must never reach an output surface *implicitly* — the
  only exceptions are the explicit, operator-armed comparison modes (Ctrl+B
  and the split comparison), which are visibly warned, provenance-marked and
  never silent. Output fails closed to black on any fault, staleness or
  generation mismatch. Any patch that weakens this is a regression by
  definition.
- **Hash pins are load-bearing.** `engine/portable_runtime.py` and the RC3
  manifests pin DOT/RC3 source and model checkpoints by SHA-256. Changing a
  pinned file without updating the manifest *and* re-running validation
  breaks the audited chain.
- Keep `src/Assembly.cs`, `src/Portal.cs` and `README.txt` version strings
  in sync — the portable build refuses to proceed when they drift.

## Development setup

1. Clone the repository (Windows x64).
2. Build the shell: `powershell -ExecutionPolicy Bypass -File ./Build.ps1`
   → `dist/HEARTLINK/FLUXFORM/`.
3. Python tooling: Python 3.10+ on `PATH` as `py` (used for packaging/tests;
   never shipped).
4. Engine work needs the real dependency set — an embedded Python/CUDA
   runtime, the pinned checkpoints and the RC3 overlay. Acquire them per
   [docs/GETTING-MODELS.md](docs/GETTING-MODELS.md) and configure
   `packaging/portable-build.config.json` from the example.
5. VOXTRIX native: `cargo build --manifest-path voxtrix/native/Cargo.toml`.

## Testing

Deterministic (no GPU / no private inputs):

```powershell
$env:PYTHONPATH = 'engine'; py -3.12 -B tests/verify_shm_protocol.py --json tests/generated/verify-shm-protocol.json
```

Runtime-gated (need the embedded Python/CUDA runtime, e.g. a portable tree's
`runtime/python.exe` or an equivalent environment):

```powershell
<tree>/runtime/python.exe -B tests/verify_cosmetrix.py
<tree>/runtime/python.exe -B tests/verify_registry.py <tree>/vendor/dot/src/dot <tree>/engine/parameter_registry.json
<tree>/runtime/python.exe -B tests/verify_roi_compositor.py --source <tree>/vendor/dot/src/dot --json tests/generated/verify-roi-compositor.json
```

Hardware-dependent (CUDA GPU + acquired checkpoints + portable tree):

```powershell
py -3.12 -B tests/validate_release.py --candidate artifacts/candidates/<build_id>
```

The full matrix includes GUI harnesses that open real windows; run it on a
quiet machine — `alpha2`, `alpha3` and `beta` contain documented
load-sensitive timing checks and are retried once by the runner.

## Style

- C#: existing owner-drawn WinForms conventions; no external UI toolkit.
- Python: standard-library first at module scope; heavy imports stay lazy.
- Rust: workspace under `voxtrix/native`, `MIT OR Apache-2.0`.
- Compact code; no speculative abstractions; match surrounding style.

## Pull requests

- One concern per PR; describe *why*, not just *what*.
- Run the deterministic checks above before submitting.
- Do not bump the version or promote release candidates in a PR.
