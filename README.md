<p align="center"><img src="ff-icon.png" width="92" alt="" /></p>
<h1 align="center">FLUXFORM</h1>
<p align="center"><strong>REALITY IS EDITABLE.</strong><br />
Real-time face transformation and optional voice conversion for Windows x64.</p>

<p align="center">
  <strong>v2.1.5 · Windows x64</strong> &nbsp; · &nbsp;
  <a href="https://fluxform.live">Website</a> &nbsp; · &nbsp;
  <a href="#install">Install</a> &nbsp; · &nbsp;
  <a href="#studio-tour">Studio tour</a> &nbsp; · &nbsp;
  <a href="#before-you-go-live">Output safety</a> &nbsp; · &nbsp;
  <a href="#build-and-contribute">Developers</a>
</p>

Build a look, save it as an identity and send a clean video feed to OBS. Face and voice processing run on your PC. You can change the lighting, adjust facial features or switch identities without putting the editor on stream.

![FLUXFORM Studio showing LYRA applied to a VESPER replay, with pinned adjustments and clean output controls](docs/screenshots/rc1-studio.png)

*Studio preview from the private 2.0.0-rc.1 build. The real pipeline is processing two bundled portraits on replay. The source export omits the restoration implementation used here. [How we captured these screens](docs/screenshots/README.md)*

## What’s new in 2.1.5

- **Studio shows what’s ready.** Check the models, camera and face source in the preview. Use the button for the next step, or press Ctrl+Enter. At small window sizes Studio keeps the preview visible when both Cues and Voice are open.
- **Star the looks you use most.** Click a portrait’s star or focus it and press F. Select Favorites to narrow the wardrobe, then Ctrl+F to search. Your favorites and sort order stay on this PC.
- **Find commands and portraits with Ctrl+K.** Try words in any order, a parameter ID such as `jaw_width`, or an identity name. A Wardrobe result takes you to the card. Only choose a Director cue if you want to apply it live.
- **See when voice output is silent.** Voice Studio and the Studio strip reflect host mute and privacy cuts. Input activity can continue while program output is silent.
- **Follow an export.** Render Studio shows saved frames and a percentage when it knows the total. The compact view keeps the first queue row and job controls in reach.

### Included from 2.1.0

- **Smoother Studio preview.** Video repaints independently while you adjust your look. Start the camera as usual. No calibration is required.
- **More reliable privacy cuts.** Ctrl+M now blocks incoming frames before clearing delayed video. This fixes a race that could leave a picture visible after a cut.
- **Steadier Clean Output.** A late preview update can no longer interrupt an eligible verified hold in Adaptive Live or Persistent mode.

## Install

**v2.1.5 is available** for Windows x64. Back up settings, identities, models and render jobs before upgrading.

| Installer | Choose it for |
| --- | --- |
| [**Download guided setup**](https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v2.1.5/FLUXFORM-Bundle-2.1.5.exe) | A walkthrough, readiness checks and component selection |
| [**Download lightweight setup**](https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v2.1.5/FLUXFORM-Setup-2.1.5.exe) | A compact native installer with the same download and verification engine |

**Skipped a component?** Open **Settings → Components** on a managed installation in the default Program Files location. Review the download size and affected users before approving a change. Close FLUXFORM normally after approval and reopen it when maintenance finishes. Virtual camera registration is separate under Clean output.

**Peer sharing is optional.** Installing its helper does not enable uploads. Review your account preferences in Settings → Sharing. An older HTTP-only release needs matching peer-enabled metadata before it can share.

Both installers require internet access and are unsigned. Compare the output of `Get-FileHash .\FLUXFORM-Bundle-2.1.5.exe -Algorithm SHA256` with [SHA256SUMS.txt](https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v2.1.5/SHA256SUMS.txt) before running. Substitute the Setup filename if you chose the lightweight installer.

[Release notes and portable archives](https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/tag/v2.1.5) · [Manual installation](docs/DISTRIBUTION.md)

### Render Studio

![Render Studio with workflow selection and an empty export queue](docs/screenshots/rc1-render.png)

Queue local video exports, pause and resume work, and compare results. Both installer configurations select Render Studio by default. If you skip it, choose **Install Render Studio** inside the app. Setup downloads about 53 MiB from Python.org and PyPI and verifies each archive. Optional AI models are separate. [Runtime details](docs/RENDER-DELIVERY.md)

### What you need

| Goal | Requirements |
| --- | --- |
| Explore the editor | Windows x64. Browse identities and inspect facial regions with the camera off. |
| Transform camera video | A compatible camera, a CUDA-capable NVIDIA GPU, verified visual checkpoints and a compatible restoration provider. |
| Convert voice | The optional VOXTRIX add-on, a compatible voice model and the RMVPE pitch model. Use a virtual audio cable or equivalent route to send audio to another app. |
| Send video to OBS | Capture the Clean Output window. The optional Windows 11 virtual camera requires elevated registration and receiver compatibility varies. |

> [!IMPORTANT]
> **The public core alone cannot reproduce the transformation shown above.** It excludes model checkpoints and the legacy GPEN implementation. Weights alone cannot supply missing code. Check the [model guide](docs/GETTING-MODELS.md) and [license matrix](docs/DEPENDENCY-ELIGIBILITY.md) before acquiring anything. Some models restrict commercial use.

## Studio tour

These screens show the **2.0.0-rc.1 interface**. The screenshots use isolated test data.

### 1 · Choose who appears on camera

![Identities showing the four bundled portraits AEON, LYRA, ORION and VESPER](docs/screenshots/rc1-identities.png)

Choose a starter portrait or supply an image you have permission to use. Save your source, adjustments, makeup and optional voice settings together. Use the cue rail to switch between up to eight identities during a show.

### 2 · Shape the look

![Eye width, height and spacing controls beside the offline anatomy preview](docs/screenshots/rc1-refinement.png)

Open **Edit look → Refinement** to see which part of the face a control affects. Use **Ctrl+K** to find a parameter by name. Pin frequent adjustments in Studio, then use Makeup and Lighting to finish the look.

### 3 · Check the feed your audience will see

![Clean Output settings showing the Adaptive Live policy, preview mirroring and virtual camera controls](docs/screenshots/rc1-output.png)

With the required components installed, select a camera and face source, start capture and wait for a verified transformation. Choose **Open clean output**. In OBS, add **Window Capture** and select **FLUXFORM Clean Output**. Make a short local recording to check framing, tracking loss and audio sync.

<details>
<summary><strong>Optional voice setup</strong> · Choose a microphone, model and output</summary>

![Voice Studio with input and output selectors and an idle pitch monitor](docs/screenshots/rc1-voice.png)

Open **Voice** and select your microphone. Use the model helper to obtain and verify RMVPE, then select an authorized voice model. Route converted audio to a separate endpoint. In the receiving app, select that route and disable any duplicate raw microphone feed. Test with headphones before going live.

[Voice architecture and routing](docs/voxtrix/)

</details>

## Before you go live

**Ctrl+M cuts FLUXFORM video to black and silences program voice together.** It discards delayed frames and disarms raw comparisons. A separate webcam or microphone source in OBS remains live. Test the cut in your receiver.

| Control | What viewers may see or hear |
| --- | --- |
| **Adaptive Live** · default on new installs | After the first verified transformation, raw video can pass when the detector sees no face. A missed detection can expose your face. An unverified detected face triggers a hold. |
| **Persistent** | Holds the last verified image during recoverable tracking loss or camera stalls. Choose this to avoid automatic raw fallback. A frozen image may remain visible indefinitely. |
| **Live Camera** | Can expose unmodified video during tracking loss. |
| **Ctrl+B and split comparison** | Can send raw camera imagery to Clean Output. Check the receiver before using either on air. |
| **Conversion failure** | Program voice falls silent. Ambient passthrough is off by default. Enabling it can let brief speech through when the classifier mistakes speech for room noise. |

Startup before verification, worker failure and explicit stop black the video feed. Always use authorized faces and voices, and disclose transformations to your audience. Read [Responsible use](docs/RESPONSIBLE-USE.md) and [Security](SECURITY.md).

## Build and contribute

The Windows shell uses .NET Framework WinForms. A Python worker handles visual inference, and an optional Rust host handles audio. The shell composes the program feed for Clean Output and the virtual camera.

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\Build.ps1
```

The build stages the shell and engine scripts in `dist/HEARTLINK/FLUXFORM/`. Runtime binaries, model weights and restricted restoration code are separate. See [BUILDING.md](BUILDING.md) for prerequisites and [CONTRIBUTING.md](CONTRIBUTING.md) for the contribution workflow.

<details>
<summary><strong>Source map and validation</strong></summary>

| Area | Start here |
| --- | --- |
| Studio, editor and output | [src](src/) · [Identity schema](FLUXIDENTITY.md) |
| Visual worker and inference | [engine](engine/) · [Vendor sources](vendor/) |
| Audio host and conversion | [voxtrix](voxtrix/) · [Voice docs](docs/voxtrix/) |
| Installers and updates | [packaging](packaging/) · [Distribution](docs/DISTRIBUTION.md) |
| Regression coverage | [tests](tests/) · [Capture notes](docs/screenshots/README.md) |
| Attribution and publication | [Provenance records](docs/sanctum/) · [Documentation index](docs/README.md) |

The authoring harness checks editor state. Visual audits capture offline layouts. Replay tests exercise inference and output transitions with controlled inputs. GPU qualification runs separately from deterministic CI. Publication checks screen for private state, checkpoints and restricted files.

</details>

### License

The FLUXFORM application source uses [Apache-2.0](LICENSE). Dependencies and model artifacts have their own terms. See [NOTICE](NOTICE) and [third-party notices](THIRD_PARTY_NOTICES). CORRUPTURE and the FLUXFORM logo are trademarks of the project owner.

<p align="center"><sub>Created and maintained by Deffy Pyah Urz · CORRUPTURE Edition</sub></p>
