# Acoustic chain contract (version 1)

The native host and the FLUXFORM shell share one chain document: the serde
form of `ChainParams` in `voxtrix/native/crates/defreal-dsp`. Version 1 is
`ACOUSTIC_CONTRACT_VERSION`. A patch with a different `acoustic_contract`
is rejected and does not change the running chain.

## Modes

| Mode | Neural worker | Published chain |
|---|---|---|
| `legacy` | Required on start | Stored chain, historical engine default until the user authors it |
| `acoustic` | Not started | Stored chain. Explicit microphone processing |
| `conversion` | Required | Stored authoring is kept. The published copy forces acoustic `bypass` and disables SONITRIX |
| `resonance` | Required | Stored chain, conversion and acoustics together |

`program_bypass` is not a user control. Setting it true is an error. It blends
the raw microphone into the program and would defeat fail-closed conversion.
`bypass` is the acoustic bypass: once settled, the chain copies its input,
which is already converted audio when a neural worker is running.

`output_mute` silences the transmit branch and the monitor branch after
processing. A settled mute clears room and limiter memory. Stop tears the
pump down, so a stopped session cannot keep emitting a room tail.

`output_volume` is a linear 0..1 program level applied at the same fan-out
point as the mute, on both branches. Unlike the acoustic chain's
`output_gain_db` — which the conversion bypass skips — it applies in every
resonant mode.

## Patch rules

`set_chain` is a partial update.

- Missing fields stay as they are.
- Out-of-range finite numbers are clamped. The ack lists `clamped` with the requested and applied values.
- Wrong types, unknown enum choices, and non-finite numbers are rejected per field and left unchanged.
- Unknown keys are listed in `unsupported` and are not stored.
- If nothing was accepted, the response is `type: error` and the revision does not move.
- A patch that restates the current value acks with `changed: false`.
- Device selection, monitor device, and sync calibration are not part of a preset.

`apply_profile` accepts a DEFREAL factory name (`Natural Presence`, `Casual Headset`,
`Lived-In Room`, `Warm Broadcast`, `Across the Room`) or a FLUXFORM speech id
(`flux-neutral`, `flux-conversation`, `flux-broadcast`, `flux-close-warm`).
Noise suppression, echo cancellation, output delay, mute, and output volume
are preserved. Those belong to the session, not the preset.

FLUXFORM speech profiles are authored for communication. They are not the
factory presets and they are not a measurement of any call client's processing.
Ambience is off in all four. `flux-neutral` sets realism to 0, which is a dry
acoustic mix.

## Ordering

```
capture -> input meter -> optional echo cancel -> optional noise suppression
  -> optional RVC (silence if conversion was requested and the worker is down)
  -> acoustic chain (gain, micprint, humanize, proximity, room, ambience, limiter, wet/dry)
  -> SONITRIX mastering
  -> dog/stage buses (off unless explicitly configured; not in the voice workspace)
  -> main branch: optional sync delay -> output volume and mute -> selected endpoint
  -> monitor branch: no main-output delay; output volume and mute;
     optional isolated codec preview
```

Codec preview copies monitor audio through the existing OPUSCOPE worker. It is
off by default and is not inserted into the transmit branch.

## Identity

Schema 1 and 2 documents are unchanged. Schema 3 may add:

```json
"acoustics": {
  "contract": 1,
  "mode": "acoustic",
  "preset": "flux-conversation",
  "chain": { }
}
```

Absence of `acoustics` means the identity does not manage the chain. Applying
it does not reset acoustics the user set elsewhere. `program_bypass: true` is
rejected. Visual-only identities stay schema 1. Voice-only identities stay
schema 2.

## What is not in this pass

ROOMLOGIC, SOUNDSTAGE, and DefDog remain in the native crates. The voice
workspace exposes codec preview and the existing local tap capture. Scene,
emitter, and dog controls stay out of the workspace because they are optional
and off by default. They are not deleted.

Calibration and offline A/B auditioning are surfaced as of the Phase-2 pass.
The calibration wizard (advanced tuning sheet) records a live reference or
imports a WAV; the native evaluator measures loudness/peak/noise/dynamics,
scores mastering candidates across four codec bitrates, and renders four
loudness-matched loudness previews (A original, B calibrated, C original
through codec, D calibrated through codec). The recommendation — when one
qualifies — applies only by explicit operator action through the validated
`set_chain` patch path; nothing about calibration is automatic. Preview and
rehearsal audio is written to files by the host: the JSON control plane
carries paths and reports, never sample data. `render_ab` rehearses any
reference WAV through the current chain (or a candidate preset document)
dry/wet/level-matched, synchronously — a pre-live tool, input-capped so the
control-plane stall stays bounded.

SIGNALTRUTH is surfaced as of the Phase-1 measurement pass: the host forwards
the serialized `signaltruth` and `opuscope` telemetry snapshots, and the
advanced tuning sheet carries a live diagnostics panel rendering the nine
stage meters and nine timing lanes. It is measurement only — no audio samples
ever cross the control plane, and the panel reads telemetry like every other
voice surface.

The first-run voice setup wizard is implemented in the Phase-2 pass: a
five-step guided dialog (welcome / devices / readiness / levels / finish)
offered once when the Voice destination first opens without saved device
selections, replayable any time from the voice test menu. Device selection
commits through the same fields the voice studio uses; the readiness step
surfaces the existing native/runtime problem diagnostics; the levels step
runs a wizard-owned muted measurement session — output mute forced, session
stopped and unmuted on every exit path, nothing audible anywhere, nothing
recorded to disk. The wizard never starts conversion and never changes
routing implicitly; both completion and skip are operator-visible persisted
preferences, and skipping never blocks any voice feature.

The loopback latency harness is implemented in the Phase-1 pass: the host's
`measure_loopback` command emits a click train into a chosen output while
recording a chosen input (physical loopback or virtual-cable routing),
matching returning click onsets against emission instants through the cpal
callback-time infrastructure — on WASAPI both sides share one
QueryPerformanceCounter clock, so the delta is the true wire latency the
audience's path adds, including endpoint buffering no in-process estimate can
know. The shell surface is `--voice-loopback` with endpoint names supplied
through FLUXFORM_LOOPBACK_OUTPUT/INPUT. First measurement on the development
machine (VB-Audio Cable A pair): median ~105 ms, spread under 1 ms across
nine clicks. Endpoint privacy consent on Windows is tracked per executable
path — the development target binary can be denied while the identical
production-path copy is granted, which the device-matrix harness surfaces.
