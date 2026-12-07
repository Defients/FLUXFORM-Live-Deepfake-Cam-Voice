# FLUX//IDENTITY — schema, workflows and tutorial preparation

FLUXFORM PORTAL `0.4.0-rc1`

FLUX//IDENTITY is the product-level persona wardrobe layered on the existing
strict, atomic, registry-backed profile foundation. It does not create a second
visual parameter system: `appearance.values` is validated by the same
`engine/parameter_registry.json` source of truth used by legacy appearance
profiles. Schema v2 optionally adds VOXTRIX voice-conversion state so a wardrobe
identity can preserve the visual and vocal sides of one local persona.

## 1. Identity document

Identities are UTF-8 JSON files stored in `identities/` beside the portable
application. Library files are named `identity-<lowercase-guid>.json`.
Previews captured inside the application are stored in
`identities/previews/`; embedded imported source images are extracted to
`faces/imported/`.

Top-level schema versions: `1` for visual-only identities, `2` when voice state is present

```json
{
  "schema_version": 1,
  "kind": "fluxform-identity",
  "id": "00000000-0000-0000-0000-000000000000",
  "name": "Example identity",
  "created_utc": "2026-01-01T00:00:00Z",
  "modified_utc": "2026-01-01T00:00:00Z",
  "compatibility": {
    "application": "FLUXFORM PORTAL",
    "minimum_version": "0.4.0",
    "parameter_registry_schema": 1,
    "parameter_count": 143
  },
  "face": {
    "avatar_path": "faces/imported/example.png",
    "source_kind": "image",
    "embedded_avatar": {
      "file_name": "example.png",
      "byte_count": 12345,
      "sha256": "hex",
      "data_base64": "base64"
    }
  },
  "appearance": {
    "values": {
      "jaw_width": -20,
      "cosmetrix_enabled": true
    }
  },
  "makeup": {
    "preset": "Natural",
    "enabled": true,
    "identity_swap": true
  },
  "performance": {
    "capture_width": 1280,
    "capture_height": 720,
    "capture_fps": 30
  },
  "preview": {
    "file": "identities/previews/preview-<guid>.png",
    "embedded_preview": {
      "file_name": "preview.png",
      "byte_count": 12345,
      "sha256": "hex",
      "data_base64": "base64"
    }
  }
}
```

`embedded_avatar`, `embedded_preview`, `performance` and `preview` are optional.
`performance` is schema support for explicit identity-level capture preferences;
the current creation UI does not silently store hardware assumptions. Hardware
selection, camera identifiers, window state and machine-specific preferences
remain global application configuration.

### Optional schema v2 voice object

A visual-only identity is still written as schema v1 for compatibility. When the
user deliberately includes voice state, the document is written as schema v2 and
adds a strict `voice` object:

```json
{
  "schema_version": 2,
  "kind": "fluxform-identity",
  "voice": {
    "model_path": "./voices/example/model.pth",
    "index_path": "./voices/example/model.index",
    "pitch": 0.0,
    "formant": 0.0,
    "index_rate": 0.0,
    "rms_mix": 0.5,
    "block_ms": 130.0,
    "crossfade_ms": 80.0,
    "extra_ms": 2000.0,
    "latency_blocks": 2,
    "noise_suppress": false,
    "echo_cancel": false,
    "output_delay_ms": 0.0
  }
}
```

The example is abbreviated: the normal `face`, `appearance`, `makeup` and other
top-level members are still present. `model_path` is required whenever `voice`
exists and must reference an RVC `.pth` file. `index_path` is optional and must
reference a `.index` file. `pitch` is -24..24 semitones, `formant` -4..4,
`index_rate`/`rms_mix` 0..1, `block_ms` 40..250, `crossfade_ms` 20..120,
`extra_ms` 250..4000, `latency_blocks` 1..4, and `output_delay_ms` 0..2000.
Unknown voice members, wrong types, unsupported extensions, empty model paths
and traversal references are rejected.

Voice model and index files are user data. They are **never embedded, copied or
redistributed** by FLUX//IDENTITY. The identity stores references only. Moving
to another machine can therefore produce a valid identity whose voice assets
are missing; relink them deliberately through the editor. Removing voice
settings from an identity returns that identity to the visual-only schema v1
form.

Unknown document members are rejected. A `voice` member inside schema v1 is
rejected; schema versions above 2 are rejected. Duplicate JSON keys, trailing
content, wrong types, out-of-range values, malformed base64, hash mismatch,
unreadable embedded imagery, oversized documents/assets and relative path
traversal are rejected. Imports never execute embedded content and never
overwrite an existing local identity; a fresh GUID is assigned.

## 2. Identity composition

The identity preserves:

- source image reference or explicit camera-only state;
- all registry-backed transformation, morphology, refinement, eye/lip/skin and
  color parameters represented in `appearance.values`;
- COSMETRIX enabled state, identity-swap state, preset name and individual
  makeup parameters;
- optional authentic transformed-output preview reference;
- optional VOXTRIX model/index references, pitch/formant/retrieval/RMS settings,
  conversion quality geometry, input conditioning and voice-output delay;
- compatibility and audit metadata.

It does not overwrite ordinary machine configuration: selected camera endpoint,
backend, camera negotiation, audio endpoint selection, monitoring settings,
window/navigation layout, output policy, scheduler/compositor settings, runtime
paths or development overrides. Voice runtime paths and audio devices are
machine configuration, not identity state.

## 2a. Included FLUX//GENESIS identities

FLUX//GENESIS — Generation I ships four original synthetic portraits as
ordinary identities: ÆON (introductory identity, listed first), LYRA, ORION and
VESPER. Their images are application assets at `assets/identities/genesis/`
(byte-exact copies of the `src/Resources/genesis/` sources, SHA-256 pinned in
`docs/sanctum/ARTIFACT_RIGHTS.json`). Each identity uses a fixed UUIDv5 id,
neutral refinement, makeup preset `Bare`, COSMETRIX disabled and no voice.

- **Seeding** runs once per startup and adds only missing included identities.
  `settings/genesis-seeded.txt` records which included ids were seeded. An
  included identity that was deleted by the user is not resurrected; the
  wardrobe menu item **Restore included GENESIS identities** recreates it
  deliberately. Existing identities, edits and preferences are never overwritten.
- **Startup face source**: when no face source is saved, ÆON is selected. Choosing
  a face never starts the camera.
- **Presentation**: included cards are pinned first in canonical order and carry
  a restrained `GENESIS` marker.

## 2b. Development state isolation

Regression and evidence modes (any command starting with `--`) redirect
identity state (`identities/`, previews, `faces/`) into a fresh temporary tree
through `FLUXFORM_IDENTITY_STATE_ROOT`, so test fixtures never reach the consumer
library. Application assets always resolve from the portable root. Developer
images for the visual audit come from `FLUXFORM_FIXTURE_DIR` (for example the
repository's `tests/generated`).

## 3. User workflows

### Create

1. Configure transformation, refinement and makeup.
2. Optionally choose and configure a local RVC `.pth` voice model in the Voice
   workspace.
3. Open **Identities → Save identity**.
4. Enter a recognizable name.
5. If live transformed output is active, leave preview capture enabled.
6. If a voice model is selected, choose whether to include VOXTRIX voice
   settings. The checkbox is deliberate: the identity references the local model
   but never copies it.
7. Save. The card is immediately available in the wardrobe.

### Update / experiment

The active identity shows an unobtrusive modified indicator when geometry,
source selection or voice-managed voice configuration diverges. Voiceless
legacy identities do not become dirty merely because global voice settings
change; they remain voice-unmanaged. The user may update it, save a new variant, revert
to the saved configuration, or discard changes after confirmation when
switching/closing.

### Apply

Selecting **Apply** validates required visual and voice assets first. Missing
voice assets block application of a voice-managed identity rather than silently
creating the wrong persona. Configuration and makeup-only visual revisions use
the existing hot-reload path. Source changes use the existing hard-privacy-
barrier avatar hot-swap path; the visual worker and camera are not restarted.
Before that barrier is dispatched, the Studio preview and Clean Output replace
the last verified transformed frame with a heavily blurred local copy. That
blurred veil remains visible while the replacement identity loads — including
in Strict output mode and even if the replacement is rejected or stalls — and
the first verified frame of the new identity crossfades in when it is actually
presented. Queued unblurred pre-switch frames are retired at the barrier, so
the veil cannot be overwritten by the old identity. A live-camera passthrough
frame is never reused as this veil. Outside this explicit identity-switch path,
privacy faults still fail closed to black.
Repeated selections are blocked while one identity command is awaiting
acknowledgment. Engine rejection or extended acknowledgment failure restores
the previous local appearance state and voice configuration where possible.
If the replacement visual identity cannot be loaded, the blurred veil remains
instead of exposing black or stale unblurred imagery.

Applying an identity **never starts microphone capture by itself**. If the
VOXTRIX conversion path is idle, voice state is restored only as configuration.
If conversion is already running and only live parameters differ, pitch,
formant, retrieval influence, RMS mix, conditioning and output delay retune at
block boundaries without a restart. If the model/index or quality geometry
differs, the already-running path is stopped, configured and started through the
native host; failure remains fail-closed silence. Applying a visual-only identity
leaves voice conversion unmanaged and unchanged.

Measured switch categories are recorded in FLUXSCOPE rows:

- `identity_switch_configuration_only_ms`
- `identity_switch_makeup_only_ms`
- `identity_switch_face_model_ms`
- `identity_switch_full_identity_ms`

### FLUX//DIRECTOR cues

The Studio cue rail turns saved identities into live performance cues. Assign a
valid identity from its wardrobe card menu (**Assign to director cue**) or from
a cue tile menu. Cue assignments are portable GUI preferences: they store only
the stable identity GUID and eight slot positions, never appearance copies,
frame data, voice audio or model payloads.

The cue rail is collapsed by default so the Studio preview keeps the vertical
space unless cues are deliberately needed. Use the **Cues** toggle in the
Studio action bar, or **Show/Hide director cue rail** in the command palette,
to expand or collapse it. The state is stored in the portable
`director_cues_expanded` preference. Collapsing hides the tiles and returns
the rail height plus its layout gap to the preview; it does not disable the
cues themselves.

Left-click a tile, choose **Fire director cue** in the command palette, or press
**Ctrl+Shift+1** through **Ctrl+Shift+8** to apply the assigned identity. Firing
a cue is deliberately not a separate transformation path: it enters the same
`ApplyIdentityRecord` flow as wardrobe activation, including draft protection,
asset validation, the blurred identity-transition veil, engine acknowledgment
and rollback. Palette firing and the keyboard shortcuts remain available while
the rail is hidden. An empty cue is deliberately inert so an accidental
performance keystroke cannot navigate away or mutate the look; assignment
remains available in the wardrobe and cue menus. A dangling identity reference
or missing visual/voice asset refuses activation without mutating the active look.
Voice-managed cues restore voice configuration through the existing VOXTRIX
rules; visual-only cues leave voice conversion unmanaged and unchanged.

### Preview

Capture uses the current transformed preview frame only — not the desktop,
window chrome or source image. Capture is deliberate and local. Encoding and
disk persistence are performed off the GUI thread after cloning the frame.
Missing previews use explicit placeholder artwork rather than falsely implying
that a source photograph is transformed output.

### Import / export

Configuration-only export is small but can reference files that do not exist on
another machine. Portable export explicitly embeds available source/preview
images. Embedded assets are limited to 16 MiB each and imports are limited to
32 MiB total JSON. Exported restricted visual model weights are never included.
Voice `.pth` and `.index` files are likewise never embedded or copied; a portable
identity export can therefore contain valid voice references that must be
relinked on the destination machine.

### Missing assets

A card is marked when required source/preview files are absent; voice-aware
cards separately report missing voice model/index files. Activation is blocked
for a missing required source or missing voice asset. **Edit → Relink source
image** copies a consented replacement into the local faces library. Voice relink
actions update references without copying large user model files; the retrieval
index can also be cleared, which disables retrieval influence for that identity.
Voice settings can be removed from an identity explicitly, returning it to
visual-only schema v1.

## 4. Legacy compatibility

Legacy schema v1/v2 appearance profiles remain readable. They contain only
parameters and therefore are not complete identities. **Import legacy profile
as identity** converts one by combining its validated parameters with the
current source reference and makeup preset metadata. Legacy profile save/load
remains available for compatibility.

## 5. Two-minute First Transformation tutorial script

Target length: approximately 120 seconds. Capture only genuine application
footage; do not substitute concept art for product UI.

| Time | Shot | Narration |
|---|---|---|
| 0:00-0:08 | Portable folder, double-click `FLUXFORM.exe` | "This is FLUXFORM, a local real-time identity studio. No account or cloud setup is required." |
| 0:08-0:18 | Welcome step | "Your appearance, your rules. First Transformation gets you to a verified live result; experienced users can skip it." |
| 0:18-0:30 | Environment step, validation visible | "FLUXFORM checks its private runtime, camera endpoints, GPU inventory and memory before asking you to start." |
| 0:30-0:42 | Camera selection and Balanced preset | "Choose your physical camera. Balanced 720p30 is a safe starting point; advanced modes remain available." |
| 0:42-0:54 | Demo source or consented import | "Use the procedural demo or import imagery you own or have permission to transform." |
| 0:54-1:10 | Press Start; live frame appears | "Now the important part: FLUXFORM waits for a real transformed frame. Black output means the output is protected, not that transformation succeeded." |
| 1:10-1:22 | Makeup workspace; enable a look | "COSMETRIX makeup is local and free. Change a look without restarting the camera." |
| 1:22-1:36 | Save identity with captured preview | "Save the complete visual persona as an identity. If you use VOXTRIX, you can include its voice settings deliberately; the thumbnail still comes only from real transformed output." |
| 1:36-1:46 | Switch between two identities | "Your wardrobe lets you return or create variations with one click." |
| 1:46-2:00 | Open Clean Output; OBS window capture | "Open the clean output, capture that window in OBS, then select OBS Virtual Camera in Discord or another receiver." |

Required genuine capture shots: welcome, environment, camera selection,
appearance selection, first transformed frame, makeup variation, save dialog,
gallery card with real preview, clean output, OBS window selection. If any shot
cannot be captured, record the exact blocker rather than substituting mock UI.

## 6. Accessibility notes

The wardrobe uses keyboard-selectable cards, visible focus rectangles,
textual state badges in addition to color, high-contrast CORRUPTURE colors,
search/sort controls, concise empty states and restrained animation. WinForms
does not expose every modern accessibility primitive; narrator semantics and
complex custom-control descriptions remain less complete than a native modern
UI framework. These are documented limitations, not hidden omissions.
