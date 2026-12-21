#!/usr/bin/env python3
"""Static virtual-camera proof invariants."""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
errors = []
source = ROOT / 'vcam/native/FluxformVcamSource'
ctl = ROOT / 'vcam/native/FluxformVcamCtl'
managed = ROOT / 'src/VirtualCamera.cs'
required = [
    source / 'FluxTransport.cpp', source / 'MediaStream.cpp', source / 'dllmain.cpp',
    ctl / 'FluxformVcamCtl.cpp', ROOT / 'vcam/native/shared/FluxTransportWriter.cpp', managed,
]
for path in required:
    if not path.exists():
        errors.append(f'missing {path.relative_to(ROOT)}')
if not errors:
    transport = (source / 'FluxTransport.cpp').read_text(encoding='utf-8')
    stream = (source / 'MediaStream.cpp').read_text(encoding='utf-8')
    dllmain = (source / 'dllmain.cpp').read_text(encoding='utf-8')
    control = (ctl / 'FluxformVcamCtl.cpp').read_text(encoding='utf-8')
    writer = managed.read_text(encoding='utf-8')
    build = (ROOT / 'Build.ps1').read_text(encoding='utf-8')
    notices = (ROOT / 'THIRD-PARTY.txt').read_text(encoding='utf-8')

    if 'attempt < 40' not in transport:
        errors.append('seqlock retry patience must exceed the ~6ms 720p write window (40x1ms); 4x1ms guaranteed black on every mid-write collision')
    if 'FLUXVCAM_WATCHDOG_MILLISECONDS 300u' not in (source / 'FluxTransport.h').read_text(encoding='utf-8'):
        errors.append('watchdog is not fixed at 300ms (must stay below the 500ms death-to-black budget)')
    if 'HeartbeatQpc' not in transport or 'StateLive' not in writer:
        errors.append('heartbeat/live-state transport path missing')
    if 'HKEY_LOCAL_MACHINE' not in dllmain:
        errors.append('COM registration no longer uses HKLM')
    for sample_clsid in ('3cad447d-f283-4af4-a3b2-6f5363309f52', '7B89B92E-FE71-42D0-8A41-E137D06EA184'):
        if sample_clsid.lower() in (dllmain + control).lower():
            errors.append('sample CLSID reused')
    if '16fa6ed9-fbc6-4ded-81eb-93f6d1f71437' not in control.lower():
        errors.append('FLUXFORM CLSID missing from controller')
    if 'SetDirectXManager' in stream:
        errors.append('proof-of-concept unexpectedly enables GPU sample buffers')
    if 'obs' in transport.lower() or 'gpl' in notices.lower() and 'virtual-camera' in notices.lower():
        pass
    if 'VCAMSAMPLE_UPSTREAM_LICENSE' not in notices:
        errors.append('third-party notices omit VCamSample attribution')
    canonical = (ROOT / 'src/CleanOutput.cs').read_text(encoding='utf-8')
    present = canonical.split('ProgramOutputEvent Present(')[1][:2600] if 'ProgramOutputEvent Present(' in canonical else ''
    if 'ProgramOutputPayloadFormat.Bitmap' in present:
        errors.append('canonical Present must never tag payload as Bitmap: production bitmap frames are converted to packed BGR24 in CopyPayload and a Bitmap tag with converted bytes silently drops every frame in byte-oriented sinks')
    if 'FluxformVcamSource.dll' in build or 'FluxformVcamCtl.exe' in build:
        errors.append('portable base build silently includes the optional driver add-on')

    # Composition parity invariants: the sink must compose through the shared
    # canonical helpers, never a forked implementation, and the conservative
    # black-on-reference escape hatch must stay removed.
    composition = ROOT / 'src/OutputComposition.cs'
    clean = (ROOT / 'src/CleanOutput.cs').read_text(encoding='utf-8')
    portal = (ROOT / 'src/Portal.cs').read_text(encoding='utf-8')
    if not composition.exists():
        errors.append('missing src/OutputComposition.cs canonical composer')
    else:
        comp = composition.read_text(encoding='utf-8')
        if 'ComposeSplitBgr24' not in comp or 'CreateBlurredBitmap' not in comp or 'CompositeFadeBgr24' not in comp:
            errors.append('canonical composer lost split/blur/fade operations')
    if "'OutputComposition.cs'" not in build:
        errors.append('OutputComposition.cs missing from the portable build')
    if 'OutputComposition.ComposeSplitBgr24' not in writer:
        errors.append('sink does not compose split comparison through the canonical helper')
    if 'OutputComposition.CreateBlurredBitmap' not in writer or 'OutputComposition.CompositeFadeBgr24' not in writer:
        errors.append('sink does not compose identity veils/fades through the canonical helper')
    if 'OutputComposition.CreateBlurredBitmap(source)' not in portal:
        errors.append('window veil no longer shares the canonical blur algorithm')
    if 'IdentityBlurBegin' not in clean:
        errors.append('canonical identity-veil event kind missing')
    if 'ProgramOutputEvent.IdentityBlurHold' not in clean:
        errors.append('host does not publish canonical identity-veil events')
    installer = (ROOT / 'vcam/Install-Vcam.ps1').read_text(encoding='utf-8')
    if "Remove-Item -LiteralPath $transport" not in installer or installer.index("Remove-Item -LiteralPath $transport") > installer.index('Copy-Item -LiteralPath $sourceDll'):
        errors.append('repair must reset the stale elevated transport file before the session can write again')
    if 'Camera transport unavailable' not in writer or 'transport-open failed' not in writer:
        errors.append('transport-open failure must be surfaced, not swallowed')
    host_source = (ROOT / 'src/VirtualCameraHost.cs').read_text(encoding='utf-8')
    if 'new Thread(HostStartLoop)' not in writer or 'hostStop.WaitOne()' not in writer:
        errors.append('device activation must run on a persistent host thread rather than blocking the frame writer')
    if 'host.Start()' in writer:
        errors.append('frame writer synchronously activates the virtual-camera device')
    if 'CoUninitialize' not in host_source or 'catch (Exception error)' not in host_source:
        errors.append('virtual-camera host activation must balance COM initialization even when native activation throws')
    if 'ReferenceFormat != ProgramOutputPayloadFormat.None' in writer and 'transport.WriteBlack' in writer.split('WriteEvent')[1].split('PackedReference')[0]:
        errors.append('conservative black-on-reference behavior reintroduced')

if errors:
    print('virtual-camera invariant validation failed:')
    for error in errors:
        print(' -', error)
    sys.exit(1)
print('virtual-camera invariant validation passed')
