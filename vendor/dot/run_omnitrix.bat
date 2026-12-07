@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "OMNITRIX_SELF=%~f0"
set "PYTHONNOUSERSITE=1"
set "PYTHONUNBUFFERED=1"
rem SANITIZED for distribution: the original development-machine interpreter path was removed.
rem Set OMNITRIX_PYTHON to your own Python 3.8 installation before use, e.g.:
rem   set "OMNITRIX_PYTHON=C:\path\to\your\python.exe"
if not defined OMNITRIX_PYTHON (
    echo [OMNITRIX] Set OMNITRIX_PYTHON to your Python interpreter first.
    endlocal & exit /b 2
)
if not exist "%OMNITRIX_PYTHON%" (
    echo [OMNITRIX] DOT Python interpreter not found.
    endlocal & exit /b 2
)
"%OMNITRIX_PYTHON%" -B -u -c "import os; p=os.environ['OMNITRIX_SELF']; s=open(p,encoding='utf-8').read(); exec(compile(s.split('\n# === OMNITRIX PYTHON PAYLOAD ===\n',1)[1],p,'exec'))" %*
set "OMNITRIX_EXIT=%ERRORLEVEL%"
endlocal & exit /b %OMNITRIX_EXIT%
# === OMNITRIX PYTHON PAYLOAD ===
# OMNITRIX 0.1.0-preview: additive launcher; no model or config patch.
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(r'C:\dot\dot')
FLAGS = {
    'DOT_FLUX_PROFILE': 'equilibrium',
    'DOT_FLUXCORE_MODE': 'fp32_graph',
    'DOT_FLUXCORE_CONCURRENCY': 'ahead',
    'DOT_FLUXCORE_RESIDENCY': 'resident',
    'DOT_FLUXCORE_HUD': 'cached',
    'DOT_FLUXCORE_COMPOSITE': 'full',
    'DOT_FLUXCORE_UI': 'wait',
    'DOT_FLUXSCOPE': 'sampled',
}
LAUNCH_HASHES = {
    'scripts/neotrix_launch.py': '1263d46d57c8cccf323c6429a717325cd5145568ca775020b009365b61b95c9b',
    'scripts/camtrix_launch.py': '6a72038d30fc6c09b4c4b87a46d0804dcfbc5732ab8c13d034148de233e0fb51',
}
PROFILES = {
    'balanced': ('personalized-start.json', 'Personalized geometry and appearance'),
    'fidelity': ('personalized-start.json', 'Same settings as balanced pending visual A/B'),
    'performance': ('personalized-geometry.json', 'Geometry only; no NEOTRIX complexion'),
    'experimental': ('experimental.json', 'Installed experimental NEOTRIX preset only'),
    'safe': ('neutral.json', 'Native camera, NEOTRIX disabled; diagnostic, not proven fallback'),
}

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def main(argv=None):
    parser = argparse.ArgumentParser(description='OMNITRIX 0.1.0-preview; no core changes.')
    parser.add_argument('--profile', choices=tuple(PROFILES), default='balanced')
    parser.add_argument('--safe', action='store_true', help='Explicit native-only diagnostic profile')
    parser.add_argument('--check', action='store_true', help='Existing NEOTRIX preflight; no camera')
    parser.add_argument('--diagnostics', action='store_true', help='Preflight plus audited launcher hashes')
    parser.add_argument('--list-profiles', action='store_true')
    parser.add_argument('--appearance', help='Explicit existing appearance JSON (absolute or DOT-relative)')
    parser.add_argument('--camera', choices=('1080p60','720p60'), default='1080p60')
    parser.add_argument('--source', default='data/1.png')
    parser.add_argument('--priority', choices=('high','normal'), default='high')
    args = parser.parse_args(argv)
    if args.list_profiles:
        for name, (_, description) in PROFILES.items():
            print('%-13s %s' % (name, description))
        return 0
    selected = 'safe' if args.safe else args.profile
    if args.safe and args.profile != 'balanced':
        parser.error('--safe cannot be combined with another --profile')
    if args.appearance and selected in ('safe','performance'):
        parser.error('Custom appearance is not accepted for safe/performance isolation trials')
    if not ROOT.is_dir():
        parser.error('DOT root not found: %s' % ROOT)
    for rel, expected in LAUNCH_HASHES.items():
        path = ROOT / rel
        if not path.is_file():
            parser.error('Missing launcher: %s' % path)
        actual = digest(path)
        if args.diagnostics:
            print('%s SHA256=%s' % (rel, actual), flush=True)
        if actual != expected:
            parser.error('Launcher drift: %s. Re-audit before using this candidate.' % rel)
    camera = ROOT / 'configs/neotrix' / ('physical-' + args.camera + '.json')
    appearance = ROOT / 'configs/neotrix' / PROFILES[selected][0]
    saved = ROOT / 'configs/neotrix-user/personalized-start.json'
    if selected in ('balanced','fidelity') and saved.is_file():
        appearance = saved
    if args.appearance:
        appearance = (ROOT / args.appearance).resolve()
    source = (ROOT / args.source).resolve()
    config = ROOT / 'configs/simswap.yaml'
    for path in (camera, appearance, source, config):
        if not path.is_file():
            parser.error('Required file missing: %s' % path)
    env = dict(os.environ)
    for k, v in FLAGS.items():
        if k in env and env[k] != v:
            print('[OMNITRIX] Session override %s -> %s' % (k, v), flush=True)
        env[k] = v
    env.pop('DOT_FLUXCORE_BENCH_LOCK', None)
    env.pop('DOT_NEOTRIX_PROFILE', None)
    env['PYTHONNOUSERSITE'] = '1'
    env['PYTHONUNBUFFERED'] = '1'
    print('\nOMNITRIX 0.1.0-preview | %s | runtime not yet verified' % selected.upper(), flush=True)
    print('Route: NEOTRIX -> CAMTRIX -> DOT / FLUXCORE', flush=True)
    print('Camera: %s\nAppearance: %s\nConfig: %s\nPriority: %s | affinity: FFFF' %
          (camera, appearance, config, args.priority), flush=True)
    print('FLUXREFINE: no new integration requested; installed core unchanged.', flush=True)
    for k,v in FLAGS.items():
        print('  %s=%s (requested)' % (k,v), flush=True)
    cmd = [sys.executable, '-B', str(ROOT / 'scripts/neotrix_launch.py'),
           '--profile', str(camera), '--neotrix', str(appearance),
           '--source', str(source), '--config', str(config), '--preset', 'natural_live',
           '--priority', args.priority, '--affinity', 'FFFF']
    # Check is also a mandatory preflight before each live start.
    rc = subprocess.call(cmd + ['--check'], cwd=str(ROOT), env=env)
    if rc != 0:
        print('[OMNITRIX] Preflight failed; no live launch.', flush=True)
        return rc
    if args.check or args.diagnostics:
        print('[OMNITRIX] PREFLIGHT PASSED; live operation unverified.', flush=True)
        return 0
    print('[OMNITRIX] Starting installed live route. No camera fallback requested.', flush=True)
    return subprocess.call(cmd, cwd=str(ROOT), env=env)

if __name__ == '__main__':
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(130)
    except OSError as exc:
        print('[OMNITRIX] ERROR: %s' % exc, file=sys.stderr)
        sys.exit(2)
