# SANCTUM//CONTINUUM — Backend Independence Roadmap

Prioritized by actual impact on public usability. Replacement must earn adoption
through objective qualification — quality, identity consistency, latency, VRAM,
stability — against the LIBERATION Golden Master, never architectural elegance.

## P0 — GPEN restoration backend (the one hard licensing blocker)

> 2026-12-06 CONTINUUM correction: GFPGAN must not be treated as a clean
> Apache-2.0 migration target. Its upstream license text incorporates
> StyleGAN2/DFDNet exceptions with non-commercial research/evaluation
> restrictions. VQFR and RestoreFormer++ source licenses are more favorable,
> but weights, third-party components, training-data lineage, and real-time
> latency remain unqualified. Backend adoption is therefore evidence-gated,
> not preselected.

**Why first:** GPEN implementation code carries *no license at all* (all rights
reserved). It cannot lawfully ship in the public source tree or any public
binary. Every other visual component is either permissively licensed code or a
user-acquired checkpoint. GPEN blocks both publication dimensions today.

**Replacement candidates (rights status requires primary-source audit; do not assume Apache-2.0):**

| Candidate | License | Notes |
|---|---|---|
| GFPGAN v1.4 | **restricted/uncertain** — upstream license includes NVIDIA StyleGAN2 and DFDNet CC-BY-NC-SA exceptions; NVIDIA language is research/evaluation-only | closest capability match (blind face restoration); same input/output contract class as GPEN; active maintenance lineage (TencentARC) |
| VQFR | Apache-2.0 | quality competitive; heavier integration |
| RestoreFormer++ | Apache-2.0 | strong quality; transformer cost profile needs latency measurement |

**Migration shape:** the restoration stage is already an isolated post-processing
pass with a blend parameter (`gpen` hot-reload control). A backend abstraction
(`restoration.py` provider interface) keeps SimSwap untouched. Checkpoint
acquisition: GFPGAN weights distribution terms must be verified — if
user-acquired, they slot into the existing NEXUS table as new entries.

**Disqualifier note:** CodeFormer is *not* a candidate (non-commercial license).

## P1 — SimSwap/ArcFace visual core (non-commercial ceiling)

CC-BY-NC + InsightFace research-only terms cap any commercial pathway forever.
Not a blocker for free non-commercial distribution with user-acquired
checkpoints, but the long-term independence target. Watch: permissively licensed
face reenactment/swap research (e.g. Apache/MIT-licensed diffusion or
encoder-decoder swap models as they mature). No replacement work in SANCTUM.

## P2 — RetinaFace detection weights

Implementation MIT; weights ride WIDER FACE non-commercial data lineage.
Alternatives: MediaPipe Face Detection (Apache-2.0, already a dependency!) or
SCRFD — InsightFace's SCRFD weights carry the same research-only constraint, so
MediaPipe is the interesting path. Low priority because user-acquisition is
acceptable for non-commercial distribution.

## P3 — Voice encoder/pitch (already nearly clear)

ContentVec (MIT) and the RMVPE implementation (Apache-2.0) remain strong code
positions. Weight handling is now explicit: ContentVec is MIT-with-attribution
pending owner sign-off, while `rmvpe.pt` is not distributed and is acquired by
the user through the pinned hash-verified helper.

## Non-goals for SANCTUM

- No backend replacement implementation (P0 is scoped, specified, and
  prioritized here; implementation is the next engineering directive).
- No quality regression tolerated: any migration candidate must match or beat
  Golden Master output on the standardized comparison harness before adoption.
