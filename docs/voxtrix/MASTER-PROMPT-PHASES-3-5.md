# VOXTRIX Phases 3–5 — Master Prompt

> Usage: paste this entire document (or the relevant phase section plus the
> bootstrap section) into a fresh Devin session at the repository root
> `<FLUXFORM-ROOT>`. Each phase is self-contained
> enough to run independently, but Phase 3 should precede 4 and 5 — later
> phases assume its decisions.

---

## 0. Bootstrap — read first, regardless of phase

### 0.1 What this system is

FLUXFORM is a local-first real-time face+voice transformation application for
live performance. VOXTRIX is its voice subsystem: a Rust native host
(`voxtrix-host.exe`) driving a Python RVC conversion worker over shared
memory, integrated into a C# WinForms shell. Phase 1 (measurement
infrastructure) and Phase 2 items A–D and F (calibration wizard, offline A/B,
first-run wizard, cold-start prewarm, ambient-classifier hardening) are
complete and validated. Full history: the devin summaries folder contains
`history_5f36fae57c424d29.md` — read it if available, but this document plus
AGENTS.md is sufficient.

### 0.2 Load-bearing operational facts — violations cause silent failure

- **Not a git repository.** Do not rely on git diff/status; keep your own
  record of what you changed.
- **Shell build**: `powershell.exe -ExecutionPolicy Bypass -File ./Build.ps1`
  → `dist/HEARTLINK/FLUXFORM/FLUXFORM.exe`. The build uses an explicit
  PowerShell source list — new `.cs` files must be added to it manually.
- **Native build**: `cd voxtrix/native && cargo build --release`. The output
  `voxtrix/native/target/release/voxtrix-host.exe` is INVISIBLE to the shell
  until copied: `cp` it into `dist/HEARTLINK/FLUXFORM/voxtrix/host/` before
  validating any shell-visible behavior. This has bitten repeatedly.
- **Python worker changes** in `voxtrix/worker/` must be mirrored into
  `dist/HEARTLINK/FLUXFORM/voxtrix/worker/` — same reason.
- **Windows microphone consent is per-executable-path.** The identical binary
  is denied under the cargo target tree but granted under dist. Hardware-input
  validation MUST use the dist copy.
- **Defender/binary-reputation noise**: rebuilding the host binary resets its
  reputation; AV scanning can multiply torch import cost ~10× in host-spawned
  Python in dev. Python-spawned Python stays fast (measured isolation: 1.7 s
  vs 22 s, same script). Do not re-chase this as a bug — it is environmental
  and documented in AGENTS.md.
- **Telemetry is pull-based**: nothing pushes; shell code must call
  `RequestTelemetry()`. The voice UI timer normally drives this — if a
  harness or feature needs telemetry outside a session, ensure the pump.
- **The validation harnesses read JSON verdicts, not exit codes** —
  `--voice-test` and siblings exit 0 either way; parse the `status` field.

### 0.3 Validation harness inventory (use these; extend rather than reinvent)

| Harness | Proves |
|---|---|
| `--resonance-test <json>` | acoustic contract + voice surface, fast (~1 min) — the standard regression gate |
| `--calibration-test <json>` | calibration wizard pipeline end-to-end |
| `--voice-wizard-test <json>` | first-run wizard state machine + screenshots |
| `--voice-prepare-test` / `--voice-prewarm-test` | cold-start preparation / prewarm adoption |
| `--voice-test <model-or-empty> <json>` | full voice chain incl. real model load |
| `tests/verify_ambient_passthrough.py` | ambient substitution wire proof |
| `examples/vadprobe.rs` / `examples/leakprobe.rs` (voxtrix-neural) | classifier measurement probes — permanent infrastructure |
| `--voice-device-matrix` / `--voice-loopback` / `--voice-soak` / `--voice-model-bench` | device probing, wire latency, endurance, inference percentiles |

Native tests: `cd voxtrix/native && cargo test --release` (152+ tests green
at Phase 2 completion — never regress this number downward silently).

### 0.4 Working philosophy — the project culture, non-negotiable

1. **Measurement before implementation.** Every threshold and design decision
   in this system rests on a probe measurement, and the probes are permanent
   committed infrastructure. Never implement on theory alone; extend or write
   a probe first. Document honest negative results (e.g., threading imports
   measurably dead, ~1%) so nobody re-attempts them.
2. **Fail-closed asymmetry.** Voice protection errors toward silence/conversion,
   never toward leaking real voice. Ambient-gate evidence may only move the
   gate toward CLOSED. When trading off, false-close is realism damage;
   false-open is privacy damage — they are not symmetric.
3. **Operator honesty.** Every feature surfaces its real state in UI copy and
   telemetry, including its limits. User-facing copy must disclose residual
   leak/failure surfaces in plain language (see RESPONSIBLE-USE.md tone).
4. **No parallel state.** Reuse existing fields/paths/preferences rather than
   duplicating; new capability rides existing validated channels
   (e.g. calibration applies through `set_chain`, not a side door).
5. **Docs are part of the deliverable.** AGENTS.md, the acoustic contract,
   and user-facing disclosure copy all update in the same pass as the code.

---

## PHASE 3 — Debts and the input-conditioning decision

**Objective:** close every open item Phase 2 left behind. Nothing new is
invented in this phase; it converts known debts into either shipped quality
or documented honest closure.

### 3.1 P2-E: input-conditioning upgrade investigation (the core item)

Context: input conditioning today is RNNoise suppression + NLMS echo
cancellation (`crates/defreal-audio/src/input_condition.rs`, `aec.rs`), fully
wired before the neural link. The upgrade question: replace or augment with
DeepFilterNet-class noise removal for materially better voice preservation.

Work items, in order — stop early if measurement kills the hypothesis:

1. **Licensing audit.** DeepFilterNet is mixed-license (MIT core, AGPL
   components historically — verify against current upstream). Determine
   precisely which artifacts FLUXFORM would redistribute and whether any
   copyleft obligation is triggered by the distribution form. Write the
   verdict into `docs/voxtrix/LICENSE-AUDIT.md` alongside the existing audit.
   If AGPL contamination is unavoidable, document it and either design the
   isolation boundary (separate process, no static linking) or reject.
2. **Standalone benchmark harness.** Before touching the product: a probe
   binary/script that runs DeepFilterNet (Python reference implementation or
   the Rust `df` crate ecosystem if mature — evaluate, don't assume) on
   corpus clips and measures: (a) noise reduction vs voice damage compared
   head-to-head with RNNoise on identical inputs — same probe philosophy as
   vadprobe/leakprobe; (b) per-frame inference cost on CPU AND on the
   target-class GPU, at the 10 ms frame quantum the pipeline requires;
   (c) model size and runtime dependency weight.
3. **The decision gate.** Integrate only if: voice-preservation quality is
   materially better (define "materially" before measuring — e.g. consonant
   spectral damage measurably lower at equal noise reduction), real-time cost
   fits the existing audio-thread budget alongside conversion on modest
   hardware, and licensing is clean or cleanly isolated. A measured REJECT is
   a valid completion — document why RNNoise remains the right tradeoff.
4. **If integrating**: same architecture as existing conditioning — before the
   neural link, bit-transparent when disabled, `set_chain`-controllable,
   telemetry-observable, session-only (never identity-document state).
   Validate through the existing acoustic harnesses plus new unit tests.

**Explicit non-goals:** do not build a general plugin architecture; do not
evaluate more than two candidate models (analysis paralysis guard); do not
degrade the existing RNNoise path — it stays as fallback regardless.

### 3.2 Manual-validation debt clearance

Automation structurally cannot cover these. Build the smallest harnesses that
let a human operator clear them in one sitting, then hand the operator a
checklist (write it into the session summary for the user):

- Wizard live room-level measurement with real speech at the real mic
- Calibration live-record path — and the product question: does real speech
  actually earn recommendations? (the automated fixture deliberately earned
  none)
- Runtime-preparation perceptual benefit on a simulated-fresh install
- Real whispering and real typing against the hardened ambient gate —
  does the synthetic-corpus threshold set hold? (see 4.2 for the systematic
  version of this)

### 3.3 Endurance-scale validation

- Soak suite at hours scale (`FLUXFORM_VOICE_SOAK_MINUTES`): memory growth,
  pump-tick percentile drift, worker stability. Overnight unattended run is
  fine; report honest numbers.
- Model bench against the real `deffy.pth` (present in this tree) — first
  real inference percentile measurement.
- Audit-log rotation stress: force rotation at retention limits, prove no
  corruption or unbounded growth.

**Phase 3 acceptance:** every item above is either shipped-and-validated or
documented as a measured rejection. `cargo test` count strictly increases.
`--resonance-test` and all prior harnesses pass. AGENTS.md updated.

---

## PHASE 4 — Measurement-closed loops

**Objective:** the Phase 1 measurements revealed numbers the product does not
yet act on. This phase closes those loops. Each item is independent; order by
user impact.

### 4.1 Wire-latency compensation

Fact: `--voice-loopback` measured ~105 ms of wire latency through the virtual
cable pair (spread < 1 ms — the cable is consistent, not variable). Today sync
clicks remain the manual final authority and "Suggest video delay" uses only
in-process estimates. Close the loop:

1. Wire the loopback measurement into the sync surface: measure-on-demand
   (explicit operator action — never automatic probing mid-session), then
   include measured cable latency in the video-delay suggestion math.
2. Honesty requirements: display both components (in-process vs wire),
   keep sync clicks as final authority in copy, refuse/honestly-report when
   no cable pair is measurable.
3. Policy decision to surface to the user explicitly: whether the measurement
   is per-session or persisted per-device. Recommend persisted per-output-
   device-key, since cable latency is a driver property — but confirm the
   measurement is stable across reboots before persisting anything.

### 4.2 Real-world ambient corpus and threshold refinement

The whisper-backstop thresholds (depth band 0.5–1.5, rhythm ≥ 0.6) rest on
synthetic corpora. Build the real-evidence pipeline:

1. A capture harness that records short labeled clips through the real mic
   path: operator whispering, speaking, typing, humming steadily, plus
   ambient silence/fan — each labeled, saved as WAV with a manifest.
2. Extend `leakprobe.rs` to ingest WAV files, not just synthesized signals
   (it already measures the right channels — add a file-input mode).
3. Re-derive the thresholds from real measurements. If they move, update the
   gate constants with the measured justification in comments, and add the
   real corpus to the test suite as fixtures (subject to size sanity).
4. Use the `ambient_whisper_blocks` telemetry (already on the wire) as a
   field-observability check: after real sessions, is the backstop firing at
   sane rates?
5. The machine-steady-hum floor is physically irreducible — do not attack it;
   the documentation is already correct.

### 4.3 Calibration recommendation-space broadening (conditional)

Prerequisite: the 3.2 manual debt item — does real speech earn
recommendations? If the answer is "rarely/never," investigate whether the
five fixed codec-scored candidates span too narrow a space for real input.
Measure first: import several real speech clips through `--calibration-test`-
style flows and inspect score margins. Only widen the candidate space if the
measurement shows the current one saturating. If real speech does earn
recommendations, close this item as validated-no-action with evidence.

**Phase 4 acceptance:** each loop closed with measurement evidence in the
commit narrative and AGENTS.md; no regression in any harness; user-facing
copy updated wherever behavior or honesty surfaces changed.

---

## PHASE 5 — Hardening sign-off

**Objective:** the voice system is feature-complete after Phases 3–4. This
phase is the evidence consolidation that makes "production-grade" a claim
with receipts rather than a vibe. Do not add features in this phase.

### 5.1 Cross-system interaction audit

The voice system interacts with privacy cut, output mute, warm visual
restart, identity apply, cue fire, and session teardown. Systematically
enumerate the interaction matrix (the AGENTS.md live-show section names most
owners) and prove each cell: ambient passthrough silenced by privacy cut
(already proven — confirm), prewarm eviction on session boundaries,
calibration application vs identity re-apply ordering, preparation pass vs
concurrent session start. Write a harness covering any cell currently only
reviewed-by-eye.

### 5.2 Modest-hardware validation

Everything was built on one CUDA machine. Validate or honestly bound: CPU-
only conversion fallback behavior, integrated-GPU behavior if applicable,
and the input-conditioning cost budget on a mid-range CPU. If validation
hardware is unavailable, the deliverable is a documented resource-cost
measurement (inference ms/block at the real block sizes, memory occupancy
numbers from telemetry) that bounds what modest hardware must supply.

### 5.3 Documentation coherence pass

AGENTS.md has accreted through many sessions. Pass over the voice sections
for contradictions and stale claims (e.g. any leak-surface text predating
the whisper backstop, any latency numbers predating wire measurement).
Verify every harness command documented actually runs as written. The user-
facing docs (RESPONSIBLE-USE.md, in-app copy) must match the final behavior
exactly — read them as a new user would.

### 5.4 Final evidence bundle

Assemble the release-evidence summary: every harness result, the endurance
numbers, the measurement tables (loopback latency, import-cost breakdown,
classifier separation tables), the licensing audit conclusion, and the open
manual-validation items with their resolutions. One document the user can
read end-to-end to know exactly what is proven, what is measured, and what
remains honestly open.

**Phase 5 acceptance:** no open contradictions between docs and behavior;
every claim in user-facing copy traceable to a measurement or test; the
evidence bundle exists and is accurate.

---

## Standing instructions for all phases

- If a measurement contradicts this document's assumptions, the measurement
  wins — update the plan and say so.
- Never regress the native test count or any harness verdict.
- Prefer extending existing probes/harnesses over new one-off scripts;
  measurement infrastructure is permanent.
- When budget runs short, cut scope before cutting validation or docs.
- End each session with: what shipped, what was measured (numbers, not
  adjectives), what was rejected and why, what remains.
