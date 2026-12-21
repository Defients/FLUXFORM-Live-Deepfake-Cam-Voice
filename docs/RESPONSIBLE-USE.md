# FLUXFORM — Responsible Identity Transformation

FLUXFORM edits reality. That power carries obligations this project takes seriously.

## Consent

Only use face and voice references you have permission to use. Consent means the
person knows and agrees — not that an image was technically obtainable.

## Disclosure

When transformed media could mislead someone about what is real, say so.
Live performance contexts, published recordings, and any audience-facing use
deserve clear disclosure.

## Never acceptable

- Fraud, deception for gain, or evasion of identity verification.
- Harmful impersonation — putting words or actions in someone's life without consent.
- Nonconsensual intimate imagery, in any form, of anyone.
- Harassment, stalking, or intimidation.

## Respecting the components

FLUXFORM's application code is Apache-2.0. The models you import are not:
visual checkpoints are non-commercial research artifacts with their own terms.
Software freedom does not override model licenses, platform rules, or local law.

## Local by design

FLUXFORM never uploads your media, your face, your voice, or your usage anywhere.
There are no accounts and no telemetry. What you create stays on your machine —
which also means the responsibility for it stays with you. The optional update
check retrieves only release metadata from the fixed GitHub Releases endpoint,
can be disabled in Settings → About, and never installs anything by itself.

An ethical notice is not a substitute for lawful behavior. It is a statement of
what this software is for: creative, consensual, honest transformation.

## Voice and ambient sound

Voice conversion is fail-closed by design: your real voice never reaches the
output, and any failure produces silence rather than passthrough. The optional
"Ambient sound passthrough" voice toggle is a deliberate, narrow exception you
must opt into yourself: sounds the classifier confidently proves are NOT voice
(typing, clicks, fan and room noise) pass through unconverted so listeners
hear a natural-sounding environment. Understand what you are accepting:

- The decision is made per sound by a classifier, not by magic. Sustained
  whispering is detected by a second evidence path (syllabic rhythm in the
  volume envelope), but that evidence needs about a second of continuous
  whispering to build — brief whispered fragments can pass before it
  engages. And a very steady monotone hum is acoustically indistinguishable
  from equipment noise: no classifier can tell them apart, so it can pass
  in your real voice. The copy beside the toggle in the app says the same.
- Sounds simultaneous with speech are still converted with the speech;
  the feature cannot separate them.
- It is a per-machine session setting, never part of an identity document, so
  no identity you load can silently turn it on. It is off by default.
- The voice surface tells you exactly when raw room sound is on the wire
  ("AMBIENT PASSTHROUGH LIVE"). The panic/privacy cut and output mute silence
  it like everything else.

If you are not comfortable with that trade, leave it off — every sound stays
converted, which is the default and the safest posture.

