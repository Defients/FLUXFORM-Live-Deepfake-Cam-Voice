"""Run the native CAMTRIX → NEOTRIX → FLUXCORE route with explicit profiles."""

import argparse
import os
from pathlib import Path
import subprocess
import sys
from time import monotonic


ROOT = Path(__file__).resolve().parents[1]


class FaceLog:
    def __init__(self):
        self.raw = os.environ.get('DOT_FACE_LOG', 'batch').lower() == 'raw'
        self.last = self.start = self.next = None
        self.count = 0

    def flush(self):
        if self.count:
            print('[FACE TRACK] No face detected (%d messages)' % self.count, flush=True)
            self.count = 0

    def feed(self, line):
        if self.raw or line.strip() != 'ERROR: No face detected!':
            self.flush()
            self.last = self.start = self.next = None
            print(line, end='', flush=True)
            return
        now = monotonic()
        if self.last is None or now-self.last > 1.5:
            self.flush()
            self.start, self.next = now, now+.5
        self.last = now
        self.count += 1
        if now >= self.next and now-self.start >= 5:
            self.flush()
            self.start, self.next = now, now+.5


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--profile', type=Path, required=True, help='Explicit CAMTRIX camera profile')
    parser.add_argument('--neotrix', type=Path, required=True, help='Separate NEOTRIX calibration JSON')
    parser.add_argument('--source', default='data/1.png')
    parser.add_argument('--preset', default='natural_live')
    parser.add_argument('--config', default='configs/simswap.yaml')
    parser.add_argument('--priority', default=os.environ.get('DOT_CAMTRIX_PRIORITY', 'high'),
                        choices=('high', 'above_normal', 'normal', 'inherit'))
    parser.add_argument('--affinity', default=os.environ.get('DOT_CAMTRIX_AFFINITY', 'FFFF'))
    parser.add_argument('--check', action='store_true', help='Validate profile files without opening any camera')
    args = parser.parse_args(argv)
    sys.path.insert(0, str(ROOT / 'src'))
    from dot.camtrix.config import load as load_camera
    from dot.neotrix.settings import load
    camera_path = args.profile.resolve(strict=True)
    profile = args.neotrix.resolve(strict=True)
    camera = load_camera(camera_path)
    if not camera.device_id:
        parser.error('Use a CAMTRIX profile bound to a persistent device_id')
    settings = load(profile)
    source = (ROOT / args.source).resolve(strict=True)
    config = (ROOT / args.config).resolve(strict=True)
    if not config.is_file():
        parser.error('--config must select a DOT configuration file')
    gate = FaceLog()
    message = 'NEOTRIX / %s / %dx%d @ %s requested / %s / priority %s / affinity %s' % (
        camera.device_id, *camera.resolution, camera.fps,
        settings.preset, args.priority, args.affinity)
    title = '// CAMTRIX / NEOTRIX / FLUXCORE'
    if sys.stdout.isatty() and os.environ.get('DOT_COLOR', '1') != '0' and os.environ.get('WT_SESSION'):
        title = '\x1b[38;2;170;112;255m'+title+'\x1b[0m'
    print(title, message, sep='\n', flush=True)
    if args.check:
        print('Preflight passed. Camera and models were not opened.')
        return 0
    env = dict(os.environ, DOT_NEOTRIX_PROFILE=str(profile), PYTHONIOENCODING='utf-8:backslashreplace')
    command = [sys.executable, '-B', str(ROOT / 'scripts' / 'camtrix_launch.py'),
               '--root', str(ROOT), '--profile', str(camera_path), '--config', str(config),
               '--source', str(source), '--preset', args.preset, '--priority', args.priority,
               '--affinity', args.affinity]
    direct = env.get('DOT_NEXUS_DIRECT') == '1'
    if direct:
        return subprocess.call(command, cwd=ROOT, env=env)
    with subprocess.Popen(command, cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          encoding='utf-8', errors='replace', bufsize=1) as child:
        try:
            for line in child.stdout:
                gate.feed(line)
            return child.wait()
        except KeyboardInterrupt:
            try:
                child.wait(timeout=5)
            except (KeyboardInterrupt, subprocess.TimeoutExpired):
                child.terminate()
                child.wait()
            return 130
        finally:
            gate.flush()


if __name__ == '__main__':
    try:
        raise SystemExit(main())
    except (OSError, TypeError, ValueError) as error:
        raise SystemExit('NEOTRIX: ' + str(error))
