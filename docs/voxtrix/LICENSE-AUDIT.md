# VOXTRIX License & Provenance Audit (working document)

Status: **not cleared for redistribution**. This is the current inventory with blockers called out.

## Code components

| component | license | status |
|---|---|---|
| DefReal DSP/audio extraction (`voxtrix/native/crates`) | local first-party source (DefReal project) | clear — same owner lineage; verify before external release |
| RVC upstream inference tree (`voxtrix/worker/rvc_core`) | MIT (liujing04 / 源文雨 / Ftps), `RVC_UPSTREAM_LICENSE` preserved | clear for use/modification; attribution required in product notices |
| RMVPE implementation (`infer/rmvpe.py` lineage) | Apache-2.0 (Dream-High/RMVPE), `RMVPE_APACHE_LICENSE` preserved | clear for use/modification; modification marker and product notices required |
| RVCRealtimeVST worker reference (`rvc_worker.py`) | MIT (RVC-BOSS), `RVC_REALTIME_VST_LICENSE.txt` preserved | clear; third-party notices (iPlug2, Steinberg VST3, Xaymar VST2, Roboto) apply only to the VST wrapper we did **not** extract — verify Steinberg notice non-applicability |
| w-okada voice-changer | MIT — reference only, no code extracted | n/a |
| pinned libopus runtime (`vendor/opus`) | BSD-3-Clause (Xiph.Org), license file vendored | clear with notice inclusion |

## Python dependency licenses (runtime-dev)

| package | license | note |
|---|---|---|
| torch 2.7.1+cu128 | BSD-3-Clause | OK |
| torchaudio 2.7.1+cu128 | BSD-style (verify exact) | OK pending exact text |
| numpy 1.26.4 | BSD | OK |
| transformers 4.49.0 | Apache-2.0 | OK — include NOTICE |
| librosa 0.10.2.post1 | ISC | OK |
| faiss-cpu 1.13.0 | MIT AND BSD-3-Clause | OK |
| soundfile 0.13.1 | BSD-3-Clause | OK (bundles libsndfile — LGPL! verify bundled binary licensing) |
| torchfcpe 0.0.4 | MIT | OK |
| scipy 1.13.1 / numba 0.68.1 | BSD | OK |
| ~~praat-parselmouth 0.4.5~~ | **GPLv3** | **excluded**: the only usage (pm/harvest F0 path) was removed from vendored `infer/rtrvc.py` on 2026-12-01. The dev runtime still has it installed; the production runtime packaging must omit it and CI should assert the wheel is absent. |

## Model/asset licensing — current disposition

1. **ContentVec-500 encoder (`assets/hubert_base/pytorch_model.bin`, sha256 cc8c20f4…)** —
   not Facebook HuBERT. Tensor identity with upstream `checkpoint_best_legacy_500.pt` is
   proven; the original ContentVec project is MIT-licensed and provides the checkpoint.
   Engineering disposition is **MIT-with-attribution**, subject to owner release-license
   sign-off. This is evidence, not legal advice.
2. **RMVPE (`assets/rmvpe/rmvpe.pt`, sha256 6d62215f…)** — byte-identical to the
   pinned `lj1995/VoiceConversionWebUI` mirror artifact. Dream-High/RMVPE Apache-2.0
   covers the vendored implementation; the weight itself is not asserted as
   redistributable. **Disposition: not bundled or source-exported.** The packaged
   `GET-VOXTRIX-MODELS.cmd`/`model_assets.py` helper performs an explicit
   user-initiated download from the pinned upstream URL and verifies byte count
   plus SHA-256 before atomically installing it.
3. **User voice models** (`model.pth` + Faiss index) — user-supplied local artifacts.
   Redistribution rights belong to model authors; product must treat them as user data,
   never bundle them, and the security boundary must treat them as untrusted input.
   The separately designated `voxtrix/voices/deffy` starter voice is the only bundled
   voice payload; the owner has attested it is their voice and granted redistribution
   permission for the VOXTRIX add-on.
4. **libsndfile binary** inside soundfile wheels is LGPL-2.1 — dynamic linking is compliant
   but notices and relinkability must be preserved in packaging.

## Byte-identification results (2026-12-06, LIBERATION II)

- **RMVPE — byte-identical.** The vendored `assets/rmvpe/rmvpe.pt`
  (sha256 `6d62215f…c193`) is byte-for-byte the upstream
  `lj1995/VoiceConversionWebUI` `rmvpe.pt` artifact downloaded from
  Hugging Face on 2026-12-06 (same sha256). LA-2's *identity* question is
  closed: the artifact is exactly the upstream RVC-mirror file. The remaining
  question is purely the weight-level license grant, not provenance.
- **HuBERT-labeled extractor is ContentVec — tensor-identical.** All 213
  tensors in the vendored `assets/hubert_base/pytorch_model.bin`
  (sha256 `cc8c20f4…2ef5`) are byte-identical (shape + content hash) to
  tensors in the upstream fairseq `checkpoint_best_legacy_500.pt`
  (ContentVec legacy 500-class, upstream file sha256 `f54b40fd…db96` per
  the innnky/contentvec Hugging Face mirror, downloaded 2026-12-06). The
  vendored file is a transformers-format conversion of that exact artifact,
  not a distinct or modified model. **Consequence:** the "Meta fairseq HuBERT
  CC-BY-NC" concern was misdirected — the artifact is auspicious3000's
  ContentVec-500 (trained on LibriSpeech), so the correct rights question is
  the license of the ContentVec weights themselves. That question is narrower
  but still formally open: the upstream repo licenses its *code* MIT and
  distributes the weights without an explicit separate weights grant.

## DeepFilterNet input-conditioning candidate audit (2026-12-10, P2-E)

Scope: the only redistribution forms under evaluation are (a) Rust inference code
statically linked into the native host plus the DeepFilterNet3 weight artifacts,
or (b) the same weight artifacts shipped as data beside the native host. Python
reference code and third-party VST/plugin wrappers are measurement tooling only
and are not redistribution candidates.

### Upstream license verdict

- Current upstream `Rikorose/DeepFilterNet` `main` at commit
  `7b14b895fe7fc42cab72b4a4c1e49c982bd6404b` (2026-11-06) states explicitly that
  **all code and model weights** are dual-licensed MIT OR Apache-2.0 at the
  recipient's option. That commit is a README-only license clarification; its
  parent is the previously measured code state `d375b2d8309e0935d165700c91da9de862a99c31`.
- The older `v0.5.6` README says only "all code"; it does not explicitly cover
  weight binaries. Do not rely on the tag alone for weight redistribution. Pin
  provenance to the post-clarification commit or to artifact bytes identical to
  the current upstream files.
- No AGPL/LGPL/copyleft rows were found in the resolved Rust dependency closures
  inspected for the candidate implementations. The AGPL hits sometimes associated
  with DeepFilterNet are third-party VST/application wrappers (for example
  `Rygtx/DeepFilterNet-VST`), not upstream DeepFilterNet. Those wrappers are not
  used.
- Verdict: licensing is **clean enough to proceed to measurement** under the
  Apache-2.0 or MIT arm, provided both upstream license texts and attribution
  notices ship with any integrated artifact. No AGPL isolation boundary is
  required because no AGPL artifact would be redistributed. This remains an
  engineering audit, not legal advice; owner release sign-off is still required.

### Implementation artifact facts measured during the audit

- crates.io `deep_filter` is stale at 0.2.5 (2022) and is not the current
  inference runtime. The usable upstream crate is the git `libDF` package at the
  pinned commit above. Its default-model feature embeds
  `models/DeepFilterNet3_onnx.tar.gz` (7,983,136 bytes, sha256
  `c94d91f70911001c946e0fabb4aa9adc37045f45a03b56008cb0c8244cb63616`).
- Upstream `deep_filter` at that commit is bit-rotted against unconstrained
  current crates: resolving tract 0.21.20 fails to compile (tract API drift plus
  an ndarray 0.15/0.16 type split). Holding the four direct tract dependencies
  at exactly 0.21.4 compiles in release mode. A dependency closure resolved for
  the direct upstream form contained 141 packages including build/proc-macro
  dependencies and no copyleft license rows.
- `deep-filter-rt` 0.2.0 is a separate crates.io maintenance slice of the same
  upstream inference runtime (MIT OR Apache-2.0), updated to current tract and
  with the model embedded uncompressed. Its resolved closure contained 123
  packages including build/proc-macro dependencies and no copyleft license rows.
  Its NOTICE correctly identifies the upstream provenance and the 2026-11-06
  weights-license clarification. The embedded model files were byte-compared
  against the pinned upstream tar member bytes:
  - `enc.onnx` 1,954,042 bytes, sha256 `7c5399d3da8a50ebef1c1a0ae421b33376aa5e45d0e92df16da7e83c9c131916` — identical
  - `erb_dec.onnx` 3,292,397 bytes, sha256 `ab669a1d10afe20911728b33053a452071042317a90581092b325da7b2f9d895` — identical
  - `df_dec.onnx` 3,340,803 bytes, sha256 `23114ce3b0f6464b763ee62f7bb8aab6b2a129a21eabd5bcfe59413db05f278a` — identical
  - `config.ini` sha256 `415eb925d44990d938fb739f514aa3662c1ec0ea836cff044fa1291b82cb4290` — identical
- Supply-chain tradeoff: direct upstream code is the cleaner provenance but is
  unmaintained against current dependency resolution unless the tract versions
  are pinned; `deep-filter-rt` is current and inference-only but introduces a
  single-maintainer downstream fork as an additional trust boundary. If either
  is integrated, pin exact versions and retain this audit's hashes.

## Required actions before release

- LA-1: owner release-license sign-off for MIT-with-attribution ContentVec-500
  redistribution (artifact identity and license evidence now recorded).
- LA-2: resolved for release packaging by **non-redistribution**: `rmvpe.pt` is excluded
  from source and add-on payloads and acquired only through the pinned, hash-verified
  user-initiated runtime download path.
- LA-3: audit transformers' loading path for `pytorch_model.bin` (ensure no unrestricted
  pickle fallback inside `from_pretrained` for this asset; prefer conversion to safetensors).
- LA-4: product notices file aggregating all attribution (RVC MIT, Dream-High RMVPE Apache-2.0,
  RVCRealtimeVST MIT, opus BSD, transformers Apache NOTICE, libsndfile LGPL, others).
- LA-5: CI check that GPLv3/LGPL-static components are absent from the shipped runtime.
- LA-6: full SBOM generation for runtime-dev once the production package set is frozen.
