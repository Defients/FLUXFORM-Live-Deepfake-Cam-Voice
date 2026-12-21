# FLUXFORM virtual camera — license audit

Status: initial Phase 2 provenance gate, 2026-12-10.

## Decision-relevant facts

The native Media Foundation proof of concept uses `smourier/VCamSample` as its
media-source implementation reference. The upstream repository is MIT-licensed
at commit `58b6d4b0e0c2c97fdffd66d23e7c8da6b89f570d`. Microsoft's
`Windows-Camera` virtual-camera sample is also MIT-licensed, but the smourier
implementation is smaller and was build-validated locally before adaptation.

Build-time native dependencies:

- `Microsoft.Windows.ImplementationLibrary` `1.0.260126.7` — MIT license in the
  NuGet package; content hash reported by NuGet
  `pXT/6g9/W9uOh7NTpGpArYGSm9W0v5EWM0Njhm3YWgKf+71hii5H5aDcD539jG9IZmjT1eT1pn67n4A6zwEQ+A==`.
- `Microsoft.Windows.CppWinRT` `3.0.260818.1` — MIT license in the NuGet
  package; content hash reported by NuGet
  `jBwP7ycb35/qnvwh+iysvelATSoIjjFtQBg29Ns1f5OVPKa1rur3VhJVQD5p3n/ADE2IAeVo/bN+EiFfztTROw==`.

## Rights posture

- MIT permits use, modification, and redistribution with copyright/license
  notice retention.
- The obligation is attribution/notice retention, not copyleft.
- OBS virtual camera code remains excluded because it is GPLv2.
- No kernel driver, commercial SDK, or closed binary is part of this design.
- Native artifacts are optional add-on components; the base portable tree must
  not require or silently install them.

## Required notices

Any distribution of the optional virtual-camera add-on must include the
`smourier/VCamSample` MIT notice and the Microsoft MIT notices for WIL and
C++/WinRT in third-party notices. Modified FLUXFORM copies must preserve the
upstream copyright header and state that they are modified.

## Boundary

This audit is an engineering provenance record, not legal advice. It authorizes
only MIT-reference-derived proof-of-concept implementation. Any additional
library, copied file, or binary dependency requires a separate row in
`docs/sanctum/ARTIFACT_RIGHTS.json` before vendoring.
