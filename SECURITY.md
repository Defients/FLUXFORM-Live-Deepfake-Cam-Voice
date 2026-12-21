# Security Policy

## Supported versions

| Version | Status |
|---|---|
| 1.1.0 | stable — security fixes land on `main` |
| 1.0.0 | superseded — upgrade recommended |

Older snapshot builds are unsupported.

## Reporting a vulnerability

FLUXFORM is maintained by a small team. Report vulnerabilities privately —
do **not** open a public issue for security defects.

- Contact: via https://deffy.me (maintainer) or a GitHub private
  vulnerability report on this repository.
- Include: affected version/commit, reproduction, impact, and whether
  private media or credentials could be exposed.
- Expect acknowledgment within a few days; coordinated disclosure is the
  default.

## Security model notes worth knowing

- **Untrusted model loading**: RVC user checkpoints are treated as
  untrusted input. The worker validates them via `model_security.py`
  preflight and loads tensors with `weights_only=True`; the neural path
  stays inside an isolated worker process.
- **Hash-pinned pipeline**: DOT/RC3 source files, overlay manifests and
  every required checkpoint are SHA-256-verified before the engine stages
  and imports them. Tampered payloads refuse to start.
- **Bounded self-repair**: `portable_runtime.py` can only restore small,
  audited files; large native/model artifacts require re-extraction.
- **Privacy gates**: raw frames never enter the verified transformed-frame
  stream. The single raw-reference sideband exists only for the explicit,
  operator-armed split comparison; it is provenance-marked
  (`PROV_SPLIT_REFERENCE`), can never be substituted for a verified frame,
  and is mirrored to the clean output only while the operator keeps the
  split armed under a persistent warning. Output otherwise clears on
  errors, stale frames, disconnects, avatar-generation changes and worker
  death.
- **No telemetry or cloud inference**: FLUXFORM performs no telemetry and no
  cloud inference. Expected network activity is limited to explicit
  user-initiated artifact downloads, explicitly consented sharing/update
  payload acquisition, and the optional release-manifest update check (a small
  fixed GitHub Releases HTTPS request that can be disabled in Settings →
  About). Update payloads are never downloaded automatically. Any other
  unexpected network behavior is a bug — please report it.
- **Local user data**: `faces/`, `identities/`, `recordings/`, `settings/`
  and `diagnostics/` are private local state and are excluded from the
  repository and release archives by construction
  (`packaging/release_inventory.py` scans every archive for leakage).
