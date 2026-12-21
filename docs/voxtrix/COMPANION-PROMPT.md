# Companion kickoff prompt — copy everything below the line, fill in the bracketed parts

---

You are continuing long-running work on FLUXFORM's VOXTRIX voice system at
`<FLUXFORM-ROOT>`.

**Before doing anything else, read these files in full — they are your
mission briefing and operating manual, and they supersede assumptions:**

1. `docs/voxtrix/MASTER-PROMPT-PHASES-3-5.md` — the complete phase plan,
   validation-harness inventory, load-bearing operational facts (build/deploy
   steps that silently fail if violated), and project-culture invariants
2. `AGENTS.md` (repository root) — accumulated system truth; treat as
   authoritative current-state documentation

Your assignment: **[Phase 3 / Phase 4 / Phase 5 — pick one, or name a
specific section such as "Phase 3, item 3.1 only"]**.

Key rules of engagement, expanded in the master prompt:

- **Measurement before implementation** — extend the existing probes; never
  build on theory alone. Document honest negative results.
- After native rebuilds, copy `voxtrix-host.exe` into the dist tree before
  validating anything shell-visible — this step is load-bearing and easy to
  forget.
- Never regress: the native test count (152+ at Phase 2 completion), or any
  harness verdict. `--resonance-test` is the fast regression gate.
- This is not a git repository — track your own changes.
- Docs (AGENTS.md + user-facing honesty copy) update in the same pass as
  code, not after.
- If measurement contradicts the plan, the measurement wins — say so and
  adapt.

When you finish (or when context runs low), close with: what shipped, what
was measured (numbers, not adjectives), what was rejected and why, what
remains — so the next session can pick up cleanly.

Begin by confirming what you've read and stating your plan for the assigned
phase before touching any code.
