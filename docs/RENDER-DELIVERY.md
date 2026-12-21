# Render Studio delivery for 2.0.0-rc.1

The WiX bundle and NSIS setup enable Render Studio by default. Clear the checkbox to skip it. Both installers use the [versioned GitHub manifest](https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v2.0.0-rc.1/fluxform-acquisition-manifest.json).

## How it works

The acquisition engine stages the six project worker scripts and downloads the Windows x64 Python embedded distribution, PyAV and NumPy directly from Python.org and PyPI. The three downloads total about 53 MiB. They are outside the core torrent and are never seeded. Each archive must pass an exact length and SHA-256 check before extraction. Interrupted downloads are cached. The installer swaps the application only after staging succeeds. An updater with no explicit choice detects chronotrix/managed.version. Explicit off omits the runtime while retaining chronotrix/jobs.

When skipped, open Render Studio and select Install Render Studio. This downloads a build-specific copy to the current Windows account under LocalAppData/FLUXFORM/RenderStudio. Repair stages a replacement and requires a worker protocol 1 response before switching. A per-user copy is specific to that app build and may need installation again after updating. Custom worker or interpreter overrides take precedence and disable this button.

## Scope

The compact runtime supports local video processing. Face transformation requires separately provisioned visual dependencies. Restyle requires separate models and backend dependencies. No model acquisition, credentials, cloud upload or paid execution is authorized by installing the runtime. The private offline package remains separate. Do not redistribute the downloaded wheels or copy their contents into public archives without reviewing the complete dependency inventory.

## Verification

Run tests/verify_render_delivery.ps1 with -App pointing at the built FLUXFORM.exe and -Scratch pointing at a new temporary folder. This downloads the real dependencies, checks corrupt-cache rejection, retries a partial download and tests worker startup. Run tests/verify_installer_packaging.py --require-artifacts --dist against the matching wrapper and manifest staging folder. Check both interactive installation paths on a clean Windows machine before publishing.
