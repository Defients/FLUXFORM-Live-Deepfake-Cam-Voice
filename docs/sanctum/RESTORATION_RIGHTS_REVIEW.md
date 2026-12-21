# Restoration Successor Rights Review — initial primary-source pass

Date: initial primary-source pass 2026-12-06; PGTFormer addendum and owner-approved
isolated benchmark acquisition 2026-12-11. Scope: rights evidence only. No
candidate was adopted and no production integration or redistribution is
authorized. Before the owner decision, the PGTFormer review inspected public
metadata and small raw source files online without retaining them. After explicit
owner approval, exact hash-pinned PGTFormer benchmark bytes were persisted only
under `artifacts/chronotrix/pgtformer-benchmark/` for isolated local
non-commercial measurement. All other candidates remain unacquired. This is not
legal advice; it is an engineering rights register for owner review.

## Verdict summary

| candidate | implementation disposition | weights disposition | current consequence |
|---|---|---|---|
| RestoreFormer++ | Apache-2.0; leading rights candidate subject to file/dependency audit | unverified; trained on FFHQ, whose dataset license is CC-BY-NC-SA-4.0; no separate authoritative weights grant located | benchmark candidate, but production adoption blocked until weights/training lineage are resolved |
| VQFR v2 | Apache-2.0 with listed third-party components; no successor-relevant non-commercial exception found in initial scan | unverified; trained on FFHQ and upstream license question remains open | benchmark candidate pending file audit, but production adoption blocked until weights/training lineage are resolved |
| GFPGAN v1.4 | not a clean permissive successor: Apache-2.0 except NVIDIA StyleGAN2 and DFDNet CC-BY-NC-SA derived components | unverified; no separate authoritative weights grant located and upstream clarification issue remains open | not a rights improvement over the project's current non-commercial posture; benchmark-only at most |
| PGTFormer | BSD-style implementation license limited to non-commercial use/redistribution; mixed CodeFormer/BasicSR/Kakao Brain/VQFR provenance requires file audit | unverified; HF checkpoint has no separate authoritative grant and training used VFHQ, whose terms are non-commercial research only with original-owner copyright and derived-data restrictions | technically leading offline temporal candidate documented for CHRONOTRIX, but even isolated benchmark acquisition requires owner approval; production/redistribution/public-core use blocked |

## Primary evidence

- GFPGAN `LICENSE`: Apache-2.0 except third-party components. The same file says
  StyleGAN2-derived code carries the NVIDIA license, whose use limitation is
  non-commercial/research/evaluation, and DFDNet-derived code is
  CC-BY-NC-SA-4.0.
  <https://github.com/TencentARC/GFPGAN/blob/master/LICENSE>
- GFPGAN weights: no separate authoritative weights license was located. An
  upstream commercial-use clarification issue for `GFPGANv1.4.pth` remains open.
  <https://github.com/TencentARC/GFPGAN/issues/652>
- RestoreFormer++ `LICENSE`: Apache-2.0.
  <https://github.com/wzhouxiff/RestoreFormerPlusPlus/blob/main/LICENSE>
- RestoreFormer++ README: both ROHQD and RestoreFormer++ were trained on FFHQ;
  pretrained models are distributed separately through release/drive channels.
  <https://github.com/wzhouxiff/RestoreFormerPlusPlus>
- VQFR `LICENSE`: Apache-2.0 except listed third-party components. The initial
  scan did not find a successor-relevant NVIDIA/DFDNet-style non-commercial
  exception, but the file is dependency-heavy and a file-level audit is still
  required before vendoring.
  <https://github.com/TencentARC/VQFR/blob/main/LICENSE>
- VQFR README/release: v2 pretrained models exist; training used FFHQ. An
  upstream issue asking for the pretrained-weights license remains open.
  <https://github.com/TencentARC/VQFR/issues/41>
- FFHQ: dataset itself is CC-BY-NC-SA-4.0; images have mixed upstream licenses;
  commercial use and derivative-model implications require counsel/owner review.
  <https://github.com/NVlabs/ffhq-dataset/blob/master/LICENSE.txt>
- PGTFormer `LICENSE`: BSD-style permission limited to non-commercial purposes;
  commercial use requires contacting Xidian University or contributors.
  <https://github.com/kepengxu/PGTFormer/blob/main/LICENSE>
- PGTFormer exact revision, checkpoint hash, dependency evidence, inference
  contract, and VFHQ lineage review are recorded in
  `chronotrix/PGTFORMER-CANDIDATE.md`. After the 2026-12-11 owner decision,
  exact pinned implementation/config/checkpoint bytes are present only in the
  isolated benchmark tree; this does not change any rights blocker.
- VFHQ: project terms say the dataset is only available for non-commercial
  research, copyright remains with original video owners, commercial exploitation
  of videos/derived data is forbidden, and redistribution is forbidden.
  <https://liangbinxie.github.io/projects/vfhq/>

## Engineering interpretation

1. RestoreFormer++ and VQFR are still worth benchmarking because their
   implementations appear materially more rights-viable than GFPGAN.
2. Weights are the hard blocker for every candidate. Even if the inference code
   is permissive, unverified weights trained on FFHQ cannot be treated as a
   clean public-core dependency.
3. GFPGAN should not be the default successor merely because it is popular or
   labeled Apache-2.0 at a high level. Its own license text contains restrictive
   upstream exceptions.
4. A benchmark may proceed as private/user-acquired evidence after owner
   approval, but benchmark use must not be represented as redistribution or
   production adoption clearance.
5. PGTFormer is architecturally attractive for offline temporal restoration but
   is not a rights improvement: implementation, weights, and training-data
   lineage all remain restricted or unverified. Its technical review does not
   preselect it.
6. The cleanest long-term paths are therefore:
   - verify authoritative weights grants from upstream maintainers;
   - train/retrain a qualified restoration model on a lawfully cleared corpus;
   - obtain explicit licensing/permission; or
   - select another candidate with unambiguous code+weights rights.

Machine-readable candidate rows are recorded in `ARTIFACT_RIGHTS.json` with
`candidate-*` kinds and `blocked`/`benchmark` replacement qualifications.
