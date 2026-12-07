# FLUXFORM — First Transformation tutorial script

Target length: approximately two minutes.
Audience: a completely nontechnical first-time user.
Tone: calm, premium, confident. No jargon. No rushed delivery.
Capture: genuine application windows only. Never mockups. Record at 1440×900 or higher, 30 or 60 FPS, with the CORRUPTURE dark theme in its default state.

## Shot sequence and narration

### Shot 1 — Launch (0:00–0:10)

Visual: double-click `FLUXFORM.exe` in the portable folder; the FLUXFORM window appears with the Studio workspace.

> "This is FLUXFORM — a real-time identity studio. Everything you're about to see runs locally on your own machine. No account. No cloud. Your camera never leaves your computer."

Recording notes: capture the real portable folder and the real first window. If the first-run wizard appears, keep it — that is the genuine experience.

### Shot 2 — Welcome (0:10–0:25)

Visual: the First Transformation welcome step, cursor hovering over **Begin First Transformation**.

> "The first time you open FLUXFORM, it offers to walk you to your first transformation — about a minute on a typical gaming PC. You can skip it, and replay it later from Help whenever you like."

Recording notes: if onboarding was already completed on the capture machine, reset it through Help → Replay First Transformation rather than deleting configuration by hand.

### Shot 3 — Camera (0:25–0:45)

Visual: the environment/camera step; the dropdown populates with the real camera; the live preview appears in the Studio surface behind the wizard.

> "FLUXFORM checks your camera, your graphics hardware, and its own inference engine. Pick your camera, and you'll see yourself immediately. Nothing is recorded and nothing is uploaded — this preview never leaves your machine."

Recording notes: use a physical camera if available. If permission is denied, show the genuine recovery guidance instead of hiding it.

### Shot 4 — First transformation (0:45–1:05)

Visual: the appearance step with the bundled demonstration artwork selected; then the transformation step as the preview becomes the transformed output; the success state appears.

> "Choose the demonstration appearance — or a photo of yourself that you have the right to use. FLUXFORM only claims success when the transformed output is really on screen. There it is. That's you, re-imagined, live."

Recording notes: the success moment must be genuine. Do not fake the timing with editing; if loading takes twelve seconds, show twelve seconds — optionally at slightly accelerated playback with a visible note.

### Shot 5 — Makeup (1:05–1:20)

Visual: close the wizard; open Edit look › Makeup from the Studio; select a visible preset; the preview updates live.

> "Makeup is part of the transformation, not a filter stuck on top. Open Edit look, pick a preset or sculpt every detail yourself — it tracks you in real time."

### Shot 6 — Saving an identity (1:20–1:35)

Visual: click **Save identity** in the Studio (or open Identities and use New identity); type a name; the card appears in the wardrobe; capture/recapture the authentic preview.

> "Now save the whole thing as an identity. One name, one click — the face reference, every refinement, the makeup, and a genuine snapshot of your transformed self. This is your wardrobe."

### Shot 7 — Switching identities (1:35–1:50)

Visual: apply a second identity card; the preview switches live; the active badge moves.

> "Switching is one click. Experiment freely — if you change something, FLUXFORM quietly tells you your identity has unsaved changes, and you can update it, save a variant, or revert."

### Shot 8 — Going live (1:50–2:05)

Visual: in the Studio action bar, choose Open clean output; cut to OBS adding a Window Capture of "FLUXFORM Clean Output"; then OBS Virtual Camera; a small inset of Discord's camera picker selecting OBS Virtual Camera.

> "To use your identity in calls, open Clean Output, capture that window in OBS, and start the OBS Virtual Camera. Then pick it in Discord — or anywhere else — like any webcam. Your appearance. Your rules."

### Closing card (2:05–2:10)

Visual: FLUXFORM logo mark on obsidian; the gallery behind, slightly dimmed.

> "FLUXFORM. Reality is editable."

## Capture assets already available

Genuine application screenshots suitable for tutorial support frames and website integration:

- `tests/generated/identity-visual-audit-v2/workspace-identities.png` — populated identity wardrobe
- `tests/generated/identity-visual-audit-v2/workspace-studio.png` — Studio command surface
- `tests/generated/identity-visual-audit-v2/workspace-makeup.png` — COSMETRIX workspace
- `tests/generated/identity-visual-audit-v2/workspace-output.png` — output workspace
- `tests/generated/identity-visual-audit-v2/workspace-help.png` — Help and recovery surface

## Recording procedure

1. Use the portable candidate on a machine with a physical camera and OBS Studio installed.
2. Close GPU-heavy applications; use the Balanced scheduler profile defaults.
3. Reset onboarding through Help → Replay First Transformation.
4. Record the FLUXFORM window with OBS Window Capture at 1440×900 or better; record narration separately.
5. Shots 4 and 7 must show real transformation output with a real or consented demonstration source. Do not use the procedural artwork as a substitute for a human-facing demo in public media without labeling it as demonstration artwork.
6. Do not edit the footage to hide loading time, black-frame recovery, or errors. If a failure occurs during capture, either fix the cause or document it — never cut around it silently.
7. Export H.264, 1080p, 30/60 FPS. Keep the unedited capture as provenance.

## Consent and responsibility line (include verbatim in description)

"FLUXFORM transforms identity in real time. Use it with consent, disclose transformation where impersonation could mislead, and never use it to deceive."
