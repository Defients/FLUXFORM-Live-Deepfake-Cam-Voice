FLUXFORM PORTAL 2.1.5 · REAL-TIME IDENTITY STUDIO
CORRUPTURE Edition · portable Windows x64 release
Created and maintained by Deffy Pyah Urz · https://deffy.me

REALITY IS EDITABLE.

STUDIO SHORTCUTS
Ctrl+Enter follows Studio’s current setup step or starts or stops the camera.
Ctrl+K searches commands, parameter IDs and identities. A Wardrobe result
opens the portrait for review. A Director cue applies the look immediately.
In Identities, click a star or focus a portrait and press F to change its
favorite status. Choose Favorites to filter and press Ctrl+F to search.
Ctrl+M cuts clean video and program voice together.

MANAGING OPTIONAL COMPONENTS
Open Settings > Components to check your installation. The default managed
Program Files installation supports individual runtime changes. Save your work
and close FLUXFORM after accepting Windows approval. Manage camera driver
registration separately in Clean output. Portable copies keep their existing
add-on workflow.

Peer-assisted setup downloads and later sharing are separate choices. Confirm
uploads for your Windows account in Settings > Sharing. Public peers can see
your IP address. An HTTP-only release cannot seed without peer metadata.

WHAT FLUXFORM IS
FLUXFORM is a local-first, real-time identity studio. It captures a camera,
transforms the live image with locally installed inference models, lets you
refine geometry, restoration, eyes, lips, skin, color and COSMETRIX makeup, can
convert voice locally through VOXTRIX when its optional runtime is present, and
publishes clean output surfaces for creative production.

FLUX//IDENTITY turns those settings into a personal wardrobe. An identity is
more than a source face: it preserves the source reference, transformation and
refinement parameters, makeup state/preset, metadata, optional VOXTRIX voice
conversion settings and an optional preview captured from the real transformed
output. Identities are local JSON documents; they are never uploaded by the
application. Voice model files remain external user data and are referenced,
never embedded or copied.

PUBLIC-CORE STATUS (v2.1.5)
This portable tree is the checkpoint-free public core. Visual inference
checkpoints and the restoration provider are user-acquired and never bundled.
On first use FLUXFORM downloads the official SimSwap release artifacts plus
the pristine upstream GPEN restoration implementation and weights on your
behalf, verifies every file against pinned upstream SHA-256 bytes, and
installs them locally; FLUXFORM never redistributes these license-restricted
artifacts. If setup is skipped or incomplete, visual transformation can still
run in a clearly labelled degraded SimSwap-only mode without neural
restoration.

SYSTEM REQUIREMENTS
• Windows x64.
• A user-writable folder for the complete portable tree.
• A compatible physical camera for normal capture.
• A CUDA-capable NVIDIA GPU is strongly recommended for the real-time SimSwap
  and restoration pipeline. Detection alone is not a compatibility guarantee;
  use the built-in portable validation result.
• No global Python, Conda, CUDA toolkit, installer or administrator launch is
  required for the portable application itself.

INSTALL / PORTABLE EXECUTION
1. Extract the complete FLUXFORM folder and keep it together.
2. Run FLUXFORM.exe from that folder.
3. Do not move FLUXFORM.exe by itself. runtime\, vendor\, engine\, assets\ and
   repair\ must remain beside it.
4. User data is local: identities\, profiles\, settings\, faces\ and
   diagnostics\. Treat these as private.

UPDATES
Settings > About can check for updates manually, and update checking on launch
is enabled by default. The check downloads only the small release manifest;
it sends no identity, settings, usage or machine data. New payloads are never
downloaded or installed automatically. Choosing Update closes FLUXFORM and
starts the separate hash-verifying acquisition helper, which replaces the
application in place while preserving user-controlled state. Portable copies
must remain user-writable; machine-wide installer copies require one UAC
consent. Portable updates use a sibling <FLUXFORM>.update-work folder for
resumable payload evidence and logs. If an update cannot start or complete,
the full release installer remains the recovery path.

FIRST TRANSFORMATION
On a genuine first run, FLUXFORM offers the First Transformation wizard. It is
skippable and replayable from Help. The guided sequence is:

1. Validate the portable runtime and inspect camera/GPU/memory capability.
2. Install or verify the visual artifacts with first-run setup: the core
   SimSwap/ArcFace checkpoints plus the upstream GPEN restoration provider.
3. Choose a physical camera and a conservative starting mode.
4. Use the bundled procedural demonstration source or import an image you own
   or have clear consent to use.
5. Start camera transformation. Cores where first-run setup was skipped or
   incomplete show a degraded SimSwap-only state; FLUXFORM does not claim
   success until a valid transformed output frame is produced.
6. Save the appearance as your first identity and optionally capture a real
   transformed-output preview.
7. Learn how to connect the clean output to OBS or Discord.

Experienced users can skip setup immediately. Interruption does not mark the
wizard complete; it can be resumed by launching it again from Help.

IDENTITIES
Use Identities → Save identity after configuring an appearance. If a voice
model is selected in the Voice workspace, the save dialog can deliberately
include VOXTRIX voice settings; inclusion is optional and stores references,
never the model bytes. Identity cards support Apply, Edit, Rename, Duplicate,
Relink source, voice repair actions, Capture/Recapture preview, Remove preview,
Export, Delete, search and sorting. One-click apply restores the complete
appearance without restarting the camera or visual inference worker when the
existing architecture permits a hot reload.

Applying an identity never starts microphone capture by itself. If voice
conversion is already running, live voice parameters retune at conversion block
boundaries; model/index or quality-geometry changes restart the voice path
through the fail-closed native host. If conversion is idle, voice state is only
restored as configuration. Visual-only identities leave voice unmanaged.

Unsaved changes are marked unobtrusively. You can update the active identity,
save a new identity, revert, or discard changes after confirmation.

Export choices:
• Configuration only — small JSON, but source images/previews and voice model
  references may be missing on another machine.
• Portable copy — explicitly embeds the source image and transformed preview
  within documented size limits. Voice .pth/.index files are never embedded or
  copied and may need relinking. Export only imagery you are authorized to
  redistribute, and treat voice references as private user data.

Imported identities are untrusted configuration data. They are schema-checked,
size-limited, image-validated, hash-checked when embedded, protected against
relative path traversal and never executed. Imports receive fresh identifiers
and never silently overwrite local identities. Legacy appearance profile schema
v1/v2 files remain readable and can be converted into identities.

REFINEMENT AND FLUX//SPECTRIX
Refinement exposes the complete registry-backed geometry, eye, lip, skin,
restoration and color-control surface. FLUX//SPECTRIX anatomical awareness is
available in that workspace while offline: hover or keyboard-focus a category
or individual control and the canonical facial instrument shows the anatomical
influence as restrained crimson geometry. The visualization describes potential
influence, not current displacement, and honestly distinguishes derived,
approximate, conditional and non-spatial controls.

SPECTRIX requires no camera, identity, neural inference, checkpoint, network
or worker startup. It is an editor-only presentation surface and never appears
in live output, transformed frames, clean output, screenshots, identity
previews, shared-memory payloads or recordings. Starting live visual processing
suspends it immediately. Use the SPECTRIX — Anatomical Awareness toggle at the
top of Refinement to enable or disable the feature; this is an application
preference, not an identity or transformation parameter.

MAKEUP
COSMETRIX makeup is free and local. Makeup state, preset and individual
registry-backed adjustments are part of an identity. Makeup-only switching is
a configuration revision and does not reload face models or restart the camera.
Disabling Makeup bypasses the cosmetic compositor where the pipeline supports
that bypass. Identity Swap can also be disabled explicitly for camera-only
cosmetics; this is a deliberate mode and is visually disclosed.

DERMATRIX BLEMISH REMOVAL
DERMATRIX is an independent Skin refinement for small facial blemishes. Hybrid
mode combines conservative automatic acne/spot detection with explicit click-to-
mark removal on the live preview; automatic mode does not intentionally target
freckles or beauty marks. Manual targets are stored as face-relative coordinates
in machine-local settings/blemish-targets.json, never inside shareable identity
or cosmetic-look exports. Left-click adds a mark while mark mode is armed,
right-click removes the nearest manual mark, and Escape exits mark mode.

VOXTRIX VOICE CONVERSION
The Voice workspace controls the local VOXTRIX conversion chain: user-supplied
RVC model/index selection, endpoint routing, input conditioning, monitoring,
pitch/formant/retrieval/RMS settings, quality/latency geometry and voice-video
sync delay. Conversion is fail-closed: a failure produces silence rather than
raw microphone passthrough. The checkpoint-free FLUXFORM core does not bundle
voice models. Any optional VOXTRIX add-on is separately packaged and separately
licensed; user voice models remain external private data.

Ambient sound passthrough is an optional session-only voice feature and remains
off by default. When explicitly enabled, sounds the local classifier proves are
not voice (typing, clicks and room noise) can pass unconverted so the output
sounds natural; speech still converts and output mute/privacy cut silence it.
The classifier boundary is documented in RESPONSIBLE-USE.md: very brief
whispered fragments and perfectly steady monotone humming can be misclassified,
so leave the feature off if that trade is unacceptable. It is never stored in
an identity and no identity apply can enable it silently.

This development-validated feature requires the VOXTRIX host, isolated Python
audio runtime, worker and vendored RVC core to be present. Those components are
not part of the checkpoint-free core archive. When authorized, the optional
VOXTRIX add-on supplies the voice runtime as a separate layer. Real microphone
and virtual-cable behavior must be verified on the target machine. The synthetic
validation source exercises the production conversion path without claiming
hardware validation.

CAMERA, PERFORMANCE AND OUTPUT
Capture exposes endpoint discovery, advertised/negotiated modes and conservative
presets. Performance exposes measured FLUXSCOPE telemetry rather than invented
numbers, including throughput, latency, memory, scheduler state and identity
switch timings after those operations are used. FLUX//TEMPO turns the measured
pipeline window into a cost atlas and reversible operator advice; it never
changes appearance values automatically.

Black output is a privacy-safe fallback, not a successful transformation. It is
used for startup before the first verified frame, hard appearance barriers,
worker errors, avatar failures, missing output and shutdown. The Persistent
output policy keeps the last verified transformation on air through tracking
loss, stale frames and camera stalls until tracking recovers; Strict, Balanced
and Continuity offer immediate or bounded blackout behavior instead. Adaptive
Live is the default for new installations and keeps the stream moving whenever
no face is detected in frame: stepping away never freezes or cuts, a face
visible but not yet verified holds the last verified frame instead, and rare
detector misses can briefly reveal the real camera image. Use Persistent if
that residual detector-miss risk is unacceptable. The separate Live Camera
output policy is a stronger explicit opt-in: during non-fatal tracking loss it
shows the live unmodified camera image, which can reveal your real appearance.
Stale frames, camera loss, worker errors, avatar failures and shutdown still
black out. Ctrl+M is the panic/privacy cut: it immediately blacks clean output
and silences program voice together for the rest of the session. Ctrl+B is a
different deliberate operator comparison:
while enabled it sends fresh unmodified camera video with explicit provenance
and a visible comparison state, then Ctrl+B or Restore transformed output
returns to the verified transformation boundary. The output menu's split
comparison is a third deliberate mode: while it is armed, the Studio preview
and the clean output both show raw input beside the transformation so
receivers can audit the difference, and the Studio warns until it is disarmed.

DISCORD, OBS AND FLUXFORM CAMERA
FLUXFORM does not secretly register a system camera. The optional FLUXFORM
Camera add-on is a separate Windows 11 virtual-camera component; installer
builds offer it as a disclosed default-selected component that you can uncheck,
and portable users install it only through the explicit elevated action in
Settings. When enabled, select FLUXFORM Camera as the video input in a
camera-aware receiver. The device carries the same verified-or-black canonical
program output as Clean Output and blacks or invalidates when FLUXFORM stops
writing. It is a preview feature: Discord and DirectShow/ffmpeg receiver proof
exists on the development machine, but the full receiver matrix is not yet
claimed. Validate routing and privacy before relying on it with other people.

OBS remains useful for scenes, compositing, recording and streaming:
1. Open FLUXFORM Clean Output.
2. In OBS, add Window Capture.
3. Select the FLUXFORM Clean Output window.
4. Crop/resize in OBS as required. Use OBS Virtual Camera if you need a virtual
   camera device through OBS.

Discord:
Select FLUXFORM Camera directly when the optional add-on is installed and
enabled, or select the virtual camera exposed by OBS. If the receiver shows
black, verify that FLUXFORM is actively transforming, that no privacy cut or
hold state is active, and that the correct clean-output path is being captured.

TROUBLESHOOTING
• Camera cannot open: close other camera applications, check Windows camera
  privacy permission, then rediscover cameras.
• Runtime validation fails: open Settings → Validate portable runtime or Repair
  portable runtime. If large runtime DLLs are corrupt or missing, re-extract the
  original package. If user-acquired model checkpoints are corrupt or missing,
  import them again from their upstream sources.
• No face / tracking loss: improve lighting, center the face and reduce
  occlusion. Under the default output policy the last verified transformation
  holds until tracking recovers; black output during tracking loss means a
  stricter output policy is selected or a hard failure occurred.
• Identity missing assets: open Edit → Relink source image, restore the file,
  or import a portable copy with embedded assets.
• Receiver shows black: confirm that the preview is live, open the clean-output
  window and verify the receiver's selected window/camera.
• Detailed local evidence: Help → Troubleshooting summary, Session diagnostics
  and Settings diagnostics.

PRIVACY AND RESPONSIBLE USE
FLUXFORM is local-first. Camera frames, microphone audio, identity previews,
face assets, voice model references and appearance/voice settings are not
uploaded by FLUX//IDENTITY, onboarding or the help system. Exporting an
identity or sharing video/voice is a deliberate user action.

Use imagery only with consent. Disclose transformed video when sharing. Do not
use FLUXFORM to impersonate, deceive, harass or evade verification systems.
Validate receiving scenes privately before using them publicly.

ADVANCED RUNTIME
The checkpoint-free portable layout is self-contained for application code and
runtime dependencies; visual inference checkpoints are user-acquired and are
not bundled:
  runtime\                  private Python runtime and CUDA-enabled libraries
  vendor\dot\               audited DOT source and configuration; checkpoints external
  vendor\fluxrefine\rc3\    hash-pinned FLUXREFINE RC3 overlay
  engine\                   PORTAL worker, validator and registry source of truth
  assets\                   generated demonstration source material
  identities\ profiles\     local appearance data; do not share carelessly
  settings\ diagnostics\    local preferences and validation evidence

Repair restores small audited source/configuration files from the bounded local
repair payload, recreates missing mutable folders and cleans stale staging.
Large Python DLLs are integrity-verified but not duplicated. User-acquired
checkpoints are hash-verified when imported but are not part of the repair
payload. Manual path overrides remain for development/troubleshooting only; use
Reset portable defaults before normal operation.

LICENSING AND DISTRIBUTION
License and provenance restrictions are material. Read THIRD-PARTY.txt before
copying or sharing this package. FLUXFORM's original code, third-party code,
model checkpoints, runtimes, fonts, artwork and demonstration assets do not all
share one license. This package is owner-authorized for public distribution as
a public preview. That authorization is not legal clearance: CUDA/cuDNN
redistribution review remains unresolved as a counsel matter, visual
checkpoints remain user-acquired/non-commercial artifacts, and the combined
work must never be sold or used commercially while those non-commercial
dependencies are in use.

SUPPORT
Project maintainer: https://deffy.me
Use Help inside the application for First Transformation, interface tours,
troubleshooting, diagnostics and third-party notices.
