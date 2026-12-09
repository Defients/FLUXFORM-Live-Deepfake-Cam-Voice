# FLUXFORM split release asset assembly

GitHub Releases limits each uploaded asset to 2 GiB. FLUXFORM release archives larger than that are published as ordered binary parts plus a `.parts.json` manifest.

For normal user-facing installation, prefer the bootstrap installers described in `packaging/INSTALLER.md`. They download the same parts, verify every part and assembled archive stream, extract directly, resume interrupted downloads, and preserve user-controlled state during upgrade/uninstall. This manual assembly document remains the recovery and air-gapped fallback path.

## Windows assembly

1. Download every part for one archive and its `.parts.json` manifest into the same empty folder.
2. From that folder, run the command recorded in the manifest. It has the form:

   ```bat
   cmd /c copy /b FLUXFORM-Portable-Win64.zip.part001+FLUXFORM-Portable-Win64.zip.part002 FLUXFORM-Portable-Win64.zip
   ```

3. Verify the assembled archive before extraction:

   ```bat
   py packaging/assemble_release_asset.py --manifest FLUXFORM-Portable-Win64.zip.parts.json --output FLUXFORM-Portable-Win64.zip
   ```

   The assembler refuses missing parts, hash-mismatched parts, and an assembled archive whose SHA-256 does not match the manifest. Do not extract an archive that fails verification.

4. Extract the base archive first. If using VOXTRIX, extract the matching add-on archive into the same directory so its payload lands in `FLUXFORM\voxtrix`.

The base application remains independently usable. The VOXTRIX archive is optional and is never required for video-only operation. When installed, it includes the `deffy` starter voice, which FLUXFORM selects only while no user voice model is configured.
