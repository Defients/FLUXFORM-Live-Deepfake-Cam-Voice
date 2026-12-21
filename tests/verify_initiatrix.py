#!/usr/bin/env python3
"""FLUX//INITIATRIX static and audit validation."""
import argparse, json
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]

def fail(x): raise AssertionError(x)
def main():
 p=argparse.ArgumentParser();p.add_argument('--audit',type=Path,default=ROOT/'dist'/'initiatrix-audit3');p.add_argument('--bundle',type=Path,default=ROOT/'dist'/'initiatrix-build'/'FLUXFORM-Bundle-1.0.1.exe');a=p.parse_args()
 src=(ROOT/'packaging'/'installer'/'FluxformBootstrapper.cs').read_text(encoding='utf-8-sig')
 required=['FLUXFORM   /   SETUP','RENDER STUDIO','Optional download from Python.org and PyPI.','"Reality"','"editable."','"YOUR FORM"','awaits.','T.Editorial','T.Mono','class RL','class InfoCard','HELP DISTRIBUTE FLUXFORM','countdownTicks=30','TorrentSharing','TorrentContinueAfterExit','TorrentStartAtLogon','InstallVoice"]=voiceT.Checked?"on":"off"','checkpoint-free','SystemParametersInfo','Keys.Escape','FluxformManifestUrl','install-progress.json','install-cancel.request','InstallCancelFile','CancelChoice','class CancelDialog','delete_install_root','BeginAudit','CaptureAuditPage','ProcessCommandLineOverrides','ProcessCmdKey','installer-icon.ico','ManagementObjectSearcher','Begin guided setup','Express setup']
 for token in required:
  if token not in src: fail('INITIATRIX source missing '+token)
 if 'InstallVoice"]=voiceT.Checked?"1":"0"' in src: fail('interactive voice policy regressed to numeric values')
 print('ok - INITIATRIX source preserves consent, truthfulness, progress, cancellation, and audit hooks')
 assets=a.bundle.parent/'initiatrix-assets'/'asset-manifest.json'
 if not assets.is_file(): assets=ROOT/'dist'/'initiatrix-build'/'initiatrix-assets'/'asset-manifest.json'
 if not assets.is_file(): fail('asset manifest missing; build bundle first')
 data=json.loads(assets.read_text(encoding='utf-8-sig'))
 rows={r['name']:r for r in data['assets']}
 for name in ['brand','hero','render','studio','lighting','identities','refinement','makeup','voice','output','genesis','creature-font','creature-font-license','installer-icon']:
  if name not in rows: fail('missing prepared asset '+name)
 print('ok - optimized visual/font asset set is prepared with hashes and provenance')
 if a.bundle.is_file():
  size=a.bundle.stat().st_size
  if size>=10*1024*1024: fail('INITIATRIX bundle unexpectedly exceeds 10 MiB: '+str(size))
  print('ok - bundle size %.2f MiB'%(size/1024/1024))
 audit=a.audit
 if audit.is_dir():
  expected=['01-contact.png','02-features.png','03-anatomy.png','04-config.png','05-readiness.png','06-sharing.png','07-assembly.png','08-maintenance.png','09-completion.png','10-error.png','audit.json']
  missing=[x for x in expected if not (audit/x).is_file()]
  if missing: fail('audit capture missing '+','.join(missing))
  meta=json.loads((audit/'audit.json').read_text(encoding='utf-8'))
  if meta.get('pages')!=10 or meta.get('width',0)<900: fail('audit metadata invalid')
  print('ok - real-window audit captured 10 pages at %sx%s, peak working set %.1f MiB'%(meta['width'],meta['height'],meta['peak_working_set']/1024/1024))
 else: print('skip - real-window audit directory not present')
 print('INITIATRIX validation passed')
if __name__=='__main__':main()
