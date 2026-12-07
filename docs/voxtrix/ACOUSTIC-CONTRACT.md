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
Noise suppression, echo cancellation, output delay, and mute are preserved.
Those belong to the session, not the preset.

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
  -> output mute
  -> main branch: optional sync delay -> selected endpoint
  -> monitor branch: no main-output delay; optional isolated codec preview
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

OPUSCOPE, calibration, SIGNALTRUTH, offline A/B, ROOMLOGIC, SOUNDSTAGE, and
DefDog remain in the native crates. The voice workspace exposes codec preview
and the existing local tap capture. Scene, emitter, and dog controls stay out
of the workspace because they are optional and off by default. They are not
deleted.
