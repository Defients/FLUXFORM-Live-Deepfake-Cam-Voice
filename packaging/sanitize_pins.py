"""SANCTUM//PURIFICATION one-shot privacy-sanitization migration.

Sanitizes machine-path residues in hash-pinned vendored artifacts and performs
the explicit, reviewable pin migration (original hashes preserved in the ledger
at docs/sanctum/PURIFICATION_MIGRATION.json). Idempotence guard: refuses to run
twice — re-running must be a deliberate act.
"""
import hashlib
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parent.parent


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    bat = ROOT / 'vendor/dot/run_omnitrix.bat'
    readme = ROOT / 'vendor/fluxrefine/rc3/README.txt'
    manifest_path = ROOT / 'vendor/fluxrefine/rc3/source_hashes.json'

    orig_bat = sha256(bat)
    orig_readme = sha256(readme)
    print('original run_omnitrix.bat sha256:', orig_bat)
    print('original rc3 README.txt sha256:', orig_readme)

    content = bat.read_text(encoding='utf-8')
    machine = 'C:' + chr(92) + 'dot' + chr(92) + 'miniconda3' + chr(92) + 'envs' + chr(92) + 'dot-clean' + chr(92) + 'python.exe'
    if machine not in content:
        print('run_omnitrix.bat already sanitized or unexpected; refusing ambiguous rewrite')
        return 2
    replacement = (
        'rem SANITIZED for distribution: the original development-machine interpreter path was removed.\r\n'
        'rem Set OMNITRIX_PYTHON to your own Python 3.8 installation before use, e.g.:\r\n'
        'rem   set "OMNITRIX_PYTHON=C:\\path\\to\\your\\python.exe"\r\n'
        'if not defined OMNITRIX_PYTHON (\r\n'
        '    echo [OMNITRIX] Set OMNITRIX_PYTHON to your Python interpreter first.\r\n'
        '    endlocal & exit /b 2\r\n'
        ')')
    sanitized = content.replace('set "OMNITRIX_PYTHON=' + machine + '"', replacement)
    if machine in sanitized:
        print('sanitization incomplete; aborting')
        return 2
    bat.write_text(sanitized, encoding='utf-8')
    new_bat = sha256(bat)
    print('sanitized run_omnitrix.bat sha256:', new_bat)

    content = readme.read_text(encoding='utf-8')
    if 'FLUXREFINE' not in content:
        print('rc3 README unexpected; refusing ambiguous rewrite')
        return 2
    sanitized = re.sub(r'[A-Za-z]:\\[^\s\r\n]*FLUXREFINE[^\s\r\n]*', '<your-local-fluxrefine-checkout>', content)
    readme.write_text(sanitized, encoding='utf-8')
    new_readme = sha256(readme)
    print('sanitized rc3 README.txt sha256:', new_readme)
    leftovers = re.findall(r'[A-Za-z]:\\[^\s\r\n]+', sanitized)
    print('remaining absolute paths in README:', leftovers)

    manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
    if manifest.get('run_omnitrix.bat') != orig_bat:
        print('pin did not match original hash; aborting manifest migration')
        return 2
    manifest['run_omnitrix.bat'] = new_bat
    manifest_path.write_text(json.dumps(manifest, indent=1, sort_keys=True) + '\n', encoding='utf-8')
    new_manifest = sha256(manifest_path)
    print('new source_hashes.json sha256:', new_manifest)

    for rel in ('engine/heartlink.py', 'engine/portable_runtime.py', 'tests/benchmark_parity.py'):
        path = ROOT / rel
        src = path.read_text(encoding='utf-8')
        old = 'SOURCE_MANIFEST = "78ecfcb54124c201a76bf133cdd0ab8c264cf5d897e3e8d566007663c5591a74"'
        if old not in src:
            print('SOURCE_MANIFEST constant not found in', rel)
            return 2
        path.write_text(src.replace(old, 'SOURCE_MANIFEST = "' + new_manifest + '"'), encoding='utf-8')
    print('SOURCE_MANIFEST constants updated')

    ledger = {
        "schema_version": 1,
        "purpose": "SANCTUM//PURIFICATION explicit privacy-sanitization migration ledger. Original hashes are preserved as provenance evidence; nothing is concealed.",
        "migrations": [
            {
                "artifact": "vendor/dot/run_omnitrix.bat",
                "original_sha256": orig_bat,
                "sanitized_sha256": new_bat,
                "reason": "embedded absolute development-machine Python interpreter path (privacy residue)",
                "scope": "single interpreter-path line replaced with an opt-in environment override; the launcher is inert in portable trees and is never executed by the runtime",
                "runtime_behavior": "unchanged — heartlink staging never invokes this file; pin verification updated in source_hashes.json"
            },
            {
                "artifact": "vendor/fluxrefine/rc3/README.txt",
                "original_sha256": orig_readme,
                "sanitized_sha256": new_readme,
                "reason": "embedded absolute development-machine project path (privacy residue)",
                "scope": "documentation-only path strings replaced with placeholders",
                "runtime_behavior": "unchanged — the file is documentation and is not pinned in the hash manifests"
            }
        ]
    }
    out = ROOT / 'docs/sanctum/PURIFICATION_MIGRATION.json'
    out.write_text(json.dumps(ledger, indent=1) + '\n', encoding='utf-8')
    print('ledger written:', out)
    return 0


if __name__ == '__main__':
    sys.exit(main())
