# Bundled Windows x64 libopus

OPUSCOPE links dynamically to libopus 1.6.1. The installer places the DLL and
its license alongside DefReal. DSP and device output operate independently
of the codec.

- Source tag: https://github.com/xiph/opus/tree/v1.6.1
- Binary: `libopus-0-278e2dd25a2793d306204c9d966fe0de.dll` from
  `av-19.0.0-cp312-abi3-win_amd64.whl` (`av.libs/`), renamed to `opus.dll`.
- SHA-256: `278e2dd25a2793d306204c9d966fe0dee6b4f56659b1ea7b759897e406980d79`
- License: the upstream `COPYING` file at tag v1.6.1.
- PE imports: `KERNEL32.dll` and `msvcrt.dll`.

To verify the pinned copy:

```powershell
Get-FileHash src-tauri/vendor/opus/windows-x64/opus.dll -Algorithm SHA256
```

New codec versions should include updated provenance, checksum, license, and
a passing native test in both channel modes at all offered target bitrates.
