"""Ensure the Python authoritative dependency inventory and C# GUI mirror agree."""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "engine"))
import dependencies


def split_args(text):
    args = []
    cur = []
    quoted = False
    esc = False
    for ch in text:
        if esc:
            cur.append(ch)
            esc = False
            continue
        if ch == chr(92) and quoted:
            cur.append(ch)
            esc = True
            continue
        if ch == '"':
            quoted = not quoted
            cur.append(ch)
            continue
        if ch == ',' and not quoted:
            args.append(''.join(cur).strip())
            cur = []
            continue
        cur.append(ch)
    if cur:
        args.append(''.join(cur).strip())
    return args


def unquote(value):
    value = value.strip()
    if value == 'null':
        return None
    if value.startswith('@"'):
        return value[2:-1]
    if value.startswith('"'):
        return value[1:-1]
    if value in ('true', 'false'):
        return value == 'true'
    return int(value) if value.isdigit() else value


cs = (ROOT / 'src' / 'Dependencies.cs').read_text(encoding='utf-8')
blocks = re.findall(r'new DependencyEntry\((.*?)\)\s*,?\s*\n', cs, re.S)
entries = []
for block in blocks:
    vals = [unquote(x) for x in split_args(block)]
    if len(vals) >= 11:
        entries.append(vals[:11])

py = list(dependencies.DEPENDENCIES)
errors = []
if len(entries) != len(py):
    errors.append('entry count mismatch: python=%d csharp=%d' % (len(py), len(entries)))
cs_by_id = {row[0]: row for row in entries}
for dep in py:
    row = cs_by_id.get(dep['id'])
    if row is None:
        errors.append('missing C# mirror for ' + dep['id'])
        continue
    checks = [
        (row[1], dep['name'], 'name'),
        (row[2], dep['engine'], 'engine'),
        (row[3], dep['required'], 'required'),
        (row[4], dep['active_in_default_config'], 'active'),
        (row[5].replace(chr(92), '/'), dep['path'], 'path'),
        (row[6], dep['size'], 'size'),
        (row[7], dep['sha256'], 'sha256'),
        (row[8], dep['license'], 'license'),
    ]
    for actual, expected, label in checks:
        if actual != expected:
            errors.append('%s %s mismatch: csharp=%r python=%r' % (dep['id'], label, actual, expected))
    expected_role = dep.get('dependency_role') or dependencies.dependency_role(dep)
    csharp_role = ('voice_runtime' if row[2] == 'audio' else
                   'restoration' if row[0] in ('gpen-restoration', 'retinaface-detector') else
                   'core_visual_swap' if row[3] else 'optional_inactive')
    if csharp_role != expected_role:
        errors.append('%s role mismatch: csharp=%r python=%r' % (dep['id'], csharp_role, expected_role))
if errors:
    raise SystemExit('dependency mirror validation failed:\n' + '\n'.join(errors))
print('dependency mirror validation passed:', len(py), 'entries')
