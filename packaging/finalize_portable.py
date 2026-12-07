"""Remove validation state from the generated portable tree, rebuild repair metadata and ZIP it."""
import argparse, hashlib, json, shutil, sys, zipfile
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
import build_portable

ROOT=Path(__file__).resolve().parent.parent

def digest(path):
    h=hashlib.sha256()
    with open(str(path),'rb') as f:
        for block in iter(lambda:f.read(1<<20),b''): h.update(block)
    return h.hexdigest()

def clean_generated(tree):
    # User/validation state must never ship: diagnostics and settings are
    # machine-local, while identities/faces are the user's personal wardrobe
    # (or, worse, test-generated artifacts from release validation runs).
    for folder in ('diagnostics','settings','identities','faces'):
        target=tree/folder
        target.mkdir(exist_ok=True)
        for child in list(target.iterdir()):
            if child.name!='README.txt':
                if child.is_dir(): shutil.rmtree(str(child))
                else: child.unlink()
    for name in ('README.txt','THIRD-PARTY.txt'):
        shutil.copy2(ROOT/name,tree/name)

def sanitize_metadata(tree):
    q=tree/'engine'/'portable-build.json'
    if q.exists():
        data=json.loads(q.read_text())
        data['runtime_baseline']='private Python 3.8.20 x64 / CUDA 11.8 dependency set'
        data['dot_baseline']='audited local DOT source snapshot'
        q.write_text(json.dumps(data,indent=2),encoding='utf-8')

def manifest(tree):
    rows=[]
    for p in sorted(tree.rglob('*')):
        if p.is_file() and p.name!='file-manifest.json':
            rows.append({'path':p.relative_to(tree).as_posix(),'size':p.stat().st_size,'sha256':digest(p)})
    (tree/'engine'/'file-manifest.json').write_text(json.dumps({'schema_version':1,'files':rows},separators=(',',':')),encoding='utf-8')
    return rows

def main():
    ap=argparse.ArgumentParser(description='Finalize a portable candidate tree for release.')
    ap.add_argument('--tree',type=Path,default=ROOT/'dist'/'PORTABLE'/'FLUXFORM',
        help='portable tree to finalize (point at artifacts/candidates/<id>/FLUXFORM for candidate builds)')
    ap.add_argument('--zip',type=Path,default=None,
        help='zip output (default: FLUXFORM-Portable-Win64.zip beside the tree)')
    args=ap.parse_args()
    tree=args.tree
    zip_path=args.zip if args.zip is not None else tree.parent/'FLUXFORM-Portable-Win64.zip'
    if not (tree/'FLUXFORM.exe').is_file():
        raise SystemExit('error: not a portable tree (FLUXFORM.exe missing): %s' % tree)
    clean_generated(tree)
    sanitize_metadata(tree)
    build_portable.build_repair_payload(tree)
    rows=manifest(tree)
    print('final files',len(rows),'uncompressed MiB',round(sum(x['size'] for x in rows)/2**20,1))
    print('writing final zip')
    build_portable.add_tree_zip(tree,zip_path)
    print(str(zip_path),round(zip_path.stat().st_size/2**20,1),'MiB')

if __name__=='__main__': main()
