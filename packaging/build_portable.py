"""Build the relocatable FLUXFORM Windows x64 portable tree and ZIP."""
import argparse, datetime, hashlib, importlib.util, json, os, shutil, stat, subprocess, sys, zipfile
from pathlib import Path

# Isolated interpreter mode (`py -I`) removes even the script directory from
# sys.path. The packaging scripts are deliberately sibling-library based, so
# restore exactly this directory rather than relying on machine PYTHONPATH.
sys.path.insert(0, str(Path(__file__).resolve().parent))

import build_voxtrix_addon
import split_release_asset

ROOT = Path(__file__).resolve().parent.parent
BUILDER_VERSION = 4  # 4 = audited DOT/RC3 source-pin preflight before copying
RUNTIME_EXCLUDES = [
    'onnxruntime', 'onnxruntime_gpu-1.18.0.dist-info', 'torchaudio', 'torchaudio-2.0.2+cu118.dist-info',
    'customtkinter', 'customtkinter-5.2.0.dist-info',
    'pytest', 'pytest-7.4.0.dist-info', '_pytest',
    # FLUXFORM's production path is the embedded SimSwap pipeline. The
    # alternate DOT faceswap/FOMM dependencies below are not imported by that
    # pipeline and are excluded from end-user distributions.
    'gdown', 'gdown-5.2.2.dist-info', 'bs4', 'beautifulsoup4-4.15.0.dist-info', 'soupsieve-2.7.dist-info',
    'sounddevice-0.4.6.dist-info', '_sounddevice_data', 'darkdetect', 'darkdetect-0.8.0.dist-info',
]

# File and directory paths beneath the copied runtime that are not part of
# the end-user inference appliance. This list is intentionally explicit: the
# runtime still contains dynamically loaded CUDA, MediaPipe and Python native
# artifacts whose deletion requires loader-level proof.
RUNTIME_PRUNE_PATHS = [
    'Library/include', 'Library/share/cmake-4.4', 'Library/share/doc', 'Library/share/man',
    'Library/share/gir-1.0', 'Library/share/locale', 'Library/share/ffmpeg/examples',
    'Library/bin/cmake.exe', 'Library/bin/ctest.exe', 'Library/bin/cpack.exe',
    'Library/bin/ccmake.exe', 'Library/bin/cmcldeps.exe', 'Library/bin/x265.exe',
    'Library/bin/rsvg-convert.exe', 'Library/bin/openssl.exe',
    'Lib/idlelib', 'Lib/test', 'Lib/turtledemo', 'Lib/ensurepip',
    'Lib/site-packages/pip', 'Lib/site-packages/pip-25.0.1.dist-info',
    'Lib/site-packages/torch/bin/nvfuser_tests.exe',
    'Lib/site-packages/torch/bin/protoc.exe',
    'Lib/site-packages/torch/lib/cusolverMg64_11.dll',
    'Lib/site-packages/torch/lib/cudnn_adv_train64_8.dll',
    'Lib/site-packages/torch/lib/cudnn_cnn_train64_8.dll',
    'Lib/site-packages/torch/lib/cudnn_ops_train64_8.dll',
    'Lib/site-packages/mediapipe/modules/hand_landmark/hand_landmark_full.tflite',
    'Lib/site-packages/mediapipe/modules/hand_landmark/hand_landmark_lite.tflite',
    'Lib/site-packages/mediapipe/modules/palm_detection/palm_detection_full.tflite',
    'Lib/site-packages/mediapipe/modules/palm_detection/palm_detection_lite.tflite',
    'Lib/site-packages/mediapipe/modules/holistic_landmark/hand_recrop.tflite',
    'Lib/site-packages/mediapipe/modules/selfie_segmentation/selfie_segmentation.tflite',
    'Lib/site-packages/mediapipe/modules/selfie_segmentation/selfie_segmentation_landscape.tflite',
    # Editable-install residue from the build machine: the .pth hard-codes the
    # developer's DOT checkout (a machine-local privacy leak that is dead on
    # end-user machines). Inference never resolves DOT through site-packages;
    # heartlink inserts the vendored vendor/dot/src at sys.path[0].
    'Lib/site-packages/__editable__.dot-1.4.0.pth', 'Lib/site-packages/dot-1.4.0.dist-info',
    # POSIX devshell tooling, never loaded by the inference appliance; their
    # embedded install prefixes are machine-specific privacy residues.
    'Library/bin/c_rehash.pl', 'Library/bin/gdbus-codegen', 'Library/bin/glib-gettextize',
    'Library/bin/icu-config', 'Library/bin/pcre2-config', 'Library/bin/sdl2-config',
    # Desktop/build metadata and unused command-line entry points. These are
    # not imported by the embedded inference runtime and carried absolute
    # build-machine prefixes in released archives.
    'Library/etc/fonts/conf.d/README',
    'Library/lib/gdk-pixbuf-2.0/2.10.0/loaders.cache',
    'Library/lib/tclConfig.sh', 'Library/lib/tdbc1.1.5/tdbcConfig.sh',
    'Library/share/thumbnailers', 'Scripts/numba', 'Scripts/pycc',
]
MODEL_FILES = [
    'simswap/arcface_model/arcface_checkpoint.tar',
    'simswap/checkpoints/people/latest_net_G.pth',
    'simswap/checkpoints/people/opt.txt',
    'simswap/checkpoints/people/iter.txt',
    'simswap/parsing_model/checkpoint/79999_iter.pth',
    'gpen/weights/GPEN-BFR-256.pth',
    'gpen/weights/RetinaFace-R50.pth',
]

def copytree(src, dst, ignore=None):
    if dst.exists(): shutil.rmtree(str(dst))
    shutil.copytree(str(src), str(dst), ignore=ignore, symlinks=False)


def clean_inherited_app_payload(dest):
    """Remove mutable-development payloads before authoritative repopulation.

    dist/HEARTLINK/FLUXFORM is both a build-output directory and a live
    development-run directory. A release candidate may therefore contain only
    the explicit application staging contract, never incidental test binaries,
    a locally installed VOXTRIX add-on, a symlink-followed vendor tree, stale
    repair payloads, an inherited runtime, development Render Studio payloads,
    or Python cache files.  Runtime, vendor and repair content are repopulated
    from explicit audited inputs later in the build; VOXTRIX is packaged only
    as its separate add-on.  CHRONOTRIX remains a development/optional-runtime
    surface until its dependency inventory has a distribution decision.
    """
    for rel in ('vendor', 'voxtrix', 'runtime', 'repair', 'chronotrix', 'vcam', 'torrent-state'):
        shutil.rmtree(str(dest / rel), ignore_errors=True)
    for path in dest.glob('FLUXFORM*.exe'):
        if path.name != 'FLUXFORM.exe' and path.is_file():
            path.unlink()
    # Editor backup artifacts (FLUXFORM.exe.before-*.bak and kin) are workspace
    # residue; the FLUXFORM*.exe sweep above cannot catch them because their
    # names end in .bak.  A release archive must never carry them regardless
    # of where in the tree an editing tool dropped them.
    for backup in dest.rglob('*.bak'):
        if backup.is_file():
            backup.unlink()
    for cache in sorted(dest.rglob('__pycache__'), key=lambda p: len(p.parts), reverse=True):
        shutil.rmtree(str(cache), ignore_errors=True)
    for dirpath, _dirnames, filenames in os.walk(str(dest)):
        for name in filenames:
            if name.endswith(('.pyc', '.pyo')):
                try:
                    (Path(dirpath) / name).unlink()
                except OSError:
                    pass


def digest(path):
    h=hashlib.sha256()
    with open(str(path),'rb') as f:
        for b in iter(lambda:f.read(1<<20),b''): h.update(b)
    return h.hexdigest()

# ---------------- build-input provenance ----------------

def load_portable_runtime_module():
    """Import engine/portable_runtime.py for its audited pin constants."""
    module_path=ROOT/'engine'/'portable_runtime.py'
    spec=importlib.util.spec_from_file_location('fluxform_portable_runtime_pins',str(module_path))
    module=importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def load_model_pins():
    """Import engine/portable_runtime.py for the pinned model hashes.

    The runtime validator is the single source of truth for checkpoint pins;
    the build must never carry a second copy. Module-level imports there are
    standard-library only, so this is safe even without the inference stack.
    """
    module_path=ROOT/'engine'/'portable_runtime.py'
    module=load_portable_runtime_module()
    return list(module.MODELS),digest(module_path)

def walk_payload_files(root,skip_cache=True):
    """Relative posix paths of payload files beneath root, mirroring copy exclusions."""
    out=[]
    for p in sorted(root.rglob('*')):
        if not p.is_file(): continue
        rel=p.relative_to(root).as_posix()
        if skip_cache and ('__pycache__' in p.parts or p.suffix=='.pyc'): continue
        out.append((rel,p))
    return out

def content_manifest(entries):
    """Strong content proof over a small file set: sha256 of sorted rel|size|sha256 lines."""
    h=hashlib.sha256()
    count=0; total=0
    for rel,p in entries:
        size=p.stat().st_size
        h.update(('%s|%d|%s\n' % (rel,size,digest(p))).encode('utf-8'))
        count+=1; total+=size
    return {'file_count':count,'total_bytes':total,'content_sha256':h.hexdigest()}

def index_manifest(root):
    """Structural proof over a large tree: sha256 of sorted rel|size lines (stat only).

    Multi-GiB runtime input trees are not re-hashed content-wise at build time:
    every byte that ships is already content-proven by the output file manifest.
    This index detects structural input drift (installs, removals, size changes)
    at negligible cost.
    """
    h=hashlib.sha256()
    count=0; total=0
    for p in sorted(root.rglob('*')):
        if not p.is_file(): continue
        rel=p.relative_to(root).as_posix()
        size=p.stat().st_size
        h.update(('%s|%d\n' % (rel,size)).encode('utf-8'))
        count+=1; total+=size
    return {'file_count':count,'total_bytes':total,'index_sha256':h.hexdigest()}

def runtime_packages(runtime):
    sp=runtime/'Lib'/'site-packages'
    if not sp.is_dir(): return []
    return sorted(p.name[:-len('.dist-info')] for p in sp.iterdir() if p.is_dir() and p.name.endswith('.dist-info'))

def runtime_python_version(runtime):
    exe=runtime/'python.exe'
    if not exe.is_file(): return None
    try:
        proc=subprocess.run([str(exe),'--version'],capture_output=True,text=True,timeout=30)
        return (proc.stdout or proc.stderr).strip() or None
    except (OSError,subprocess.SubprocessError):
        return None

def verify_model_pins(models_dir,pins):
    """Verify pinned checkpoint inputs by size+sha256 before any copying happens.

    Returns (records, errors). Pin verification is build-critical: a wrong or
    corrupted checkpoint input can never produce a validatable artifact.
    """
    records=[]; errors=[]
    for item in pins:
        rel=item['path'].split('saved_models/',1)[-1]
        path=models_dir/rel
        record={'path':rel,'name':item['name'],'pin_sha256':item['sha256'],'pinned':True}
        if not path.is_file():
            record['status']='missing'
            errors.append('models: pinned checkpoint missing: %s (%s)' % (path,item['name']))
        else:
            size=path.stat().st_size
            record['size']=size
            if size!=item['size']:
                record['status']='wrong-size'
                errors.append('models: %s has size %d, pin expects %d (%s)' % (path,size,item['size'],item['name']))
            else:
                actual=digest(path)
                record['sha256']=actual
                if actual!=item['sha256']:
                    record['status']='wrong-sha256'
                    errors.append('models: %s sha256 %s does not match pin %s (%s)' % (path,actual,item['sha256'],item['name']))
                else:
                    record['status']='pin-match'
        records.append(record)
    return records,errors

def verify_source_pins(dot_dir,rc3_dir,include_restoration):
    """Verify DOT/RC3 source inputs against the audited pin manifests before copying.

    engine/heartlink.py enforces these pins again at runtime staging, so an
    input tree that diverges from the audited bytes produces an artifact that
    fail-closes on every launch. Catching that here costs seconds; catching it
    in release validation costs a full build cycle. Restricted GPEN pins are
    verified only when the restoration implementation is part of the copy —
    core builds exclude those files by design and their absence is not an error.
    """
    errors=[]
    source_manifest=rc3_dir/'source_hashes.json'
    update_manifest=rc3_dir/'update_hashes.json'
    restricted_manifest=rc3_dir/'restricted_gpen_hashes.json'
    for path,label in ((source_manifest,'RC3 source manifest'),(update_manifest,'RC3 overlay manifest'),
                       (restricted_manifest,'restricted GPEN source manifest')):
        if not path.is_file():
            errors.append('rc3: required file missing: %s (%s)' % (path,label))
    if errors:
        return errors
    # The manifest files are themselves audited inputs.  The 2026-12-10 draft
    # candidate demonstrated the failure mode when this was missing: the input
    # tree's update_hashes.json drifted from the runtime pin, the build copied
    # it anyway, and the first structural validation of the finished artifact
    # failed closed.  Catch that before paying for a multi-GiB copy.
    runtime_pins=load_portable_runtime_module()
    for path,label,constant in (
            (source_manifest,'RC3 source manifest','SOURCE_MANIFEST'),
            (update_manifest,'RC3 overlay manifest','UPDATE_MANIFEST'),
            (restricted_manifest,'restricted GPEN source manifest','GPEN_SOURCE_MANIFEST')):
        expected=getattr(runtime_pins,constant)
        actual=digest(path)
        if actual!=expected:
            errors.append('rc3: %s sha256 %s does not match runtime audited pin %s; regenerate or audit the input manifest before building' % (label,actual,expected))
    if errors:
        return errors
    baseline=json.loads(source_manifest.read_text(encoding='utf-8'))
    for rel,pin in sorted(baseline.items()):
        path=dot_dir/rel
        if not path.is_file():
            errors.append('dot: pinned source missing: %s' % path)
        elif digest(path)!=pin:
            errors.append('dot: %s sha256 does not match the audited source pin (line-ending or content drift in the input tree)' % path)
    overlay=json.loads(update_manifest.read_text(encoding='utf-8'))
    for rel,pin in sorted(overlay.items()):
        path=rc3_dir/'updates'/rel
        if not path.is_file():
            errors.append('rc3: pinned overlay file missing: %s' % path)
        elif digest(path)!=pin:
            errors.append('rc3: %s sha256 does not match the audited overlay pin' % path)
    if include_restoration:
        restricted=json.loads(restricted_manifest.read_text(encoding='utf-8'))
        for rel,pin in sorted(restricted.items()):
            path=dot_dir/rel
            if not path.is_file():
                errors.append('dot: pinned restricted GPEN file missing: %s' % path)
            elif digest(path)!=pin:
                errors.append('dot: %s sha256 does not match the audited restricted GPEN pin' % path)
    return errors

def model_sidecar_entries(models_dir,pins):
    """Hash the small unpinned model-sidecar files (opt.txt/iter.txt) that ship."""
    pinned_rels={item['path'].split('saved_models/',1)[-1] for item in pins}
    entries=[]
    for rel in MODEL_FILES:
        if rel in pinned_rels: continue
        path=models_dir/rel
        if path.is_file(): entries.append((rel,path))
    return entries

def input_provenance(inputs,config_path,pins,pins_sha256,model_records):
    provenance={'schema_version':1,
        'builder':{'script':'packaging/build_portable.py','sha256':digest(Path(__file__).resolve()),
                   'builder_version':BUILDER_VERSION,'python':sys.version.split()[0]},
        'created_utc':datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None).isoformat(timespec='seconds')+'Z',
        'config':{'path':'portable-build.config.json (machine-local path omitted)' if config_path.is_file() else None,
                  'sha256':digest(config_path) if config_path.is_file() else None},
        'hashing_policy':'small input trees are content-hashed; the multi-GiB runtime input is structurally indexed because every shipped byte is content-proven by engine/file-manifest.json',
        'prune_rules':{'runtime_excludes':list(RUNTIME_EXCLUDES),'runtime_prune_paths':list(RUNTIME_PRUNE_PATHS)},
        'inputs':{}}
    runtime=inputs['runtime']
    runtime_entry={'path':'<machine-local runtime input omitted>','python_version':runtime_python_version(runtime),'packages':runtime_packages(runtime)}
    runtime_entry.update(index_manifest(runtime))
    provenance['inputs']['runtime']=runtime_entry
    dot=inputs['dot']
    dot_entries=walk_payload_files(dot/'src')
    for rel in ('scripts/camtrix_launch.py','scripts/neotrix_launch.py','run_omnitrix.bat','LICENSE'):
        p=dot/rel
        if p.is_file(): dot_entries.append((rel,p))
    for name in ('simswap.aesthetrix.yaml','simswap.yaml','simswap.aesthetrix.ocular.yaml'):
        p=dot/'configs'/name
        if p.is_file(): dot_entries.append(('configs/'+name,p))
    dot_entry={'path':'<machine-local DOT input omitted>','copied_subset':content_manifest(dot_entries)}
    provenance['inputs']['dot']=dot_entry
    rc3=inputs['rc3']
    rc3_entries=walk_payload_files(rc3/'updates')
    for name in ('README.txt','source_hashes.json','update_hashes.json','restricted_gpen_hashes.json'):
        p=rc3/name
        if p.is_file(): rc3_entries.append((name,p))
    provenance['inputs']['rc3']={'path':'<machine-local RC3 input omitted>','copied_subset':content_manifest(rc3_entries)}
    app=inputs['app']
    # The staging tree is also a live development-run directory.  Mutable user
    # state never ships (the tree copy purges these directories and rebuilds
    # them empty), so it cannot be build input: hashing it would both record
    # content the artifact does not depend on and race the live workspace
    # (voice-audit rotation once failed a build mid-hash).  The single
    # exception is profiles/Neutral.json, which the build resurrects into the
    # artifact explicitly and which therefore remains hashed here.
    never_shipped=('identities/','faces/','recordings/','settings/','diagnostics/','torrent-state/')
    app_entries=[]
    for rel,p in walk_payload_files(app,skip_cache=False):
        if rel.startswith(never_shipped):
            continue
        if rel.startswith('profiles/') and rel!='profiles/Neutral.json':
            continue
        app_entries.append((rel,p))
    provenance['inputs']['app']={'path':'<machine-local app staging input omitted>','content':content_manifest(app_entries)}
    provenance['inputs']['models']={'path':'<machine-local model input omitted>',
        'pins_source':'engine/portable_runtime.py','pins_source_sha256':pins_sha256,
        'pinned_files':model_records,
        'sidecar_files':content_manifest(model_sidecar_entries(inputs['models'],pins))}
    demo=inputs.get('demo_avatar')
    if demo is not None and demo.is_file():
        provenance['inputs']['demo_avatar']={'path':'<machine-local demo input omitted>','sha256':digest(demo),'size':demo.stat().st_size}
    return provenance

def ignore_runtime(directory, names):
    ignored=[]
    for name in names:
        if name == '__pycache__' or name == 'conda-meta' or name.endswith(('.pyc','.pdb','.lib','.exp')) or (Path(directory).name == 'site-packages' and name in RUNTIME_EXCLUDES):
            ignored.append(name)
    return ignored

def remove_globs(base, patterns):
    for pattern in patterns:
        for path in base.glob(pattern):
            if path.is_dir(): shutil.rmtree(str(path), ignore_errors=True)
            elif path.exists(): path.unlink()

def copy_runtime(src, dst):
    copytree(src, dst, ignore_runtime)
    sp=dst/'Lib'/'site-packages'
    for name in RUNTIME_EXCLUDES:
        p=sp/name
        if p.is_dir(): shutil.rmtree(str(p), ignore_errors=True)
        elif p.exists(): p.unlink()
    remove_globs(sp, ['torch/include','torch/test','torch/utils/benchmark','torch/utils/tensorboard',
                      'matplotlib/tests','numpy/tests','scipy/tests','skimage/**/tests','cv2/data/haarcascades*'])
    for rel in RUNTIME_PRUNE_PATHS:
        p=dst/rel
        if p.is_dir(): shutil.rmtree(str(p), ignore_errors=True)
        elif p.exists(): p.unlink()
    for name in ('dev.txt','x.txt'):
        p=dst/name
        if p.exists(): p.unlink()

def copy_dot(src, dst, saved_models, include_restoration=True):
    (dst/'src').parent.mkdir(parents=True, exist_ok=True)
    def ignore_dot(directory, names):
        ignored=[name for name in names if name == '__pycache__' or name.endswith(('.pyc','.pyo'))]
        # PUBLIC_CORE candidates must not carry the permission-restricted GPEN
        # implementation. Private reference candidates retain it and verify it
        # through restricted_gpen_hashes.json.
        if not include_restoration and Path(directory).name == 'gpen':
            ignored.extend(name for name in names if name != 'retinaface')
        return ignored
    copytree(src/'src', dst/'src', ignore_dot)
    (dst/'scripts').mkdir(parents=True, exist_ok=True)
    for rel in ('scripts/camtrix_launch.py','scripts/neotrix_launch.py','run_omnitrix.bat','LICENSE'):
        target=dst/rel; target.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(src/rel,target)
    (dst/'configs').mkdir(parents=True,exist_ok=True)
    for name in ('simswap.aesthetrix.yaml','simswap.yaml','simswap.aesthetrix.ocular.yaml'):
        p=src/'configs'/name
        if p.is_file(): shutil.copy2(p,dst/'configs'/name)
    # DERMATRIX/TRACHEATRIX target files are machine-local facial/body marks.
    # They must never travel inside a distributable portable tree; FLUXFORM's
    # supported blemish marks live in the stripped user settings directory.
    for name in ('derma_targets.json','trachea_target.json'):
        private = dst/'configs'/name
        if private.exists(): private.unlink()
    if saved_models is not None:
        for rel in MODEL_FILES:
            source=saved_models/rel
            if not source.is_file(): raise FileNotFoundError(str(source))
            target=dst/'saved_models'/rel; target.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(source,target)

def copy_rc3(src, dst):
    dst.mkdir(parents=True, exist_ok=True)
    for name in ('README.txt','source_hashes.json','update_hashes.json','restricted_gpen_hashes.json'):
        shutil.copy2(src/name,dst/name)
    copytree(src/'updates',dst/'updates',shutil.ignore_patterns('__pycache__','*.pyc'))

def build_repair_payload(dest):
    repair=dest/'repair'; repair.mkdir(exist_ok=True)
    payload=repair/'portable-repair.zip'
    prefixes=('engine/','vendor/dot/src/','vendor/dot/configs/','vendor/dot/scripts/','vendor/fluxrefine/rc3/','profiles/','assets/')
    exact={'vendor/dot/run_omnitrix.bat','vendor/dot/LICENSE','README.txt','THIRD-PARTY.txt'}
    with zipfile.ZipFile(str(payload),'w',zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        for p in sorted(dest.rglob('*')):
            if not p.is_file() or p==payload: continue
            rel=p.relative_to(dest).as_posix()
            if rel != 'engine/file-manifest.json' and (rel.startswith(prefixes) or rel in exact):
                z.write(str(p),rel)

def read_portal_version():
    """Single-source version truth: Assembly.cs informational version, cross-checked
    against the GUI display constant and the distributed README header."""
    import re
    assembly = (ROOT/'src'/'Assembly.cs').read_text(encoding='utf-8')
    match = re.search(r'AssemblyInformationalVersion\("([^"]+)"\)', assembly)
    version = match.group(1) if match else None
    errors = []
    if version is None:
        errors.append('version: AssemblyInformationalVersion not found in src/Assembly.cs')
        return None, errors
    portal = (ROOT/'src'/'Portal.cs').read_text(encoding='utf-8')
    const = re.search(r'private const string Version = "([^"]+)"', portal)
    if not const or const.group(1) != version:
        errors.append('version: src/Portal.cs Version constant %r does not match AssemblyInformationalVersion %r'
                      % (const.group(1) if const else None, version))
    readme = (ROOT/'README.txt').read_text(encoding='utf-8').splitlines()
    if not readme or version not in readme[0]:
        errors.append('version: README.txt first line %r does not contain the assembly version %r'
                      % (readme[0] if readme else '', version))
    return version, errors

def audit_release_zip(path):
    forbidden=("FLUXFORM/settings/heartlink.xml","FLUXFORM/settings/heartlink.xml.bak")
    with zipfile.ZipFile(str(path)) as archive:
        names=[info.filename.replace("\\","/") for info in archive.infolist()]
    seen=set(); repeated=set()
    for name in names:
        if name in seen: repeated.add(name)
        seen.add(name)
    duplicates=sorted(repeated)
    state=[name for name in names if name.startswith(("FLUXFORM/identities/","FLUXFORM/faces/","FLUXFORM/recordings/","FLUXFORM/settings/")) and not name.endswith("README.txt")]
    problems=[]
    if duplicates: problems.append("duplicate zip entries: "+", ".join(duplicates[:8]))
    if state: problems.append("user-state payload entries: "+", ".join(state[:8]))
    if any(name in names for name in forbidden): problems.append("private heartlink settings are present")
    if problems:
        raise ValueError(path.name+" failed release payload audit: "+"; ".join(problems))


def distribution_record(zip_path):
    size=zip_path.stat().st_size
    if size < split_release_asset.GITHUB_ASSET_LIMIT:
        return {"mode":"direct","assets":[{"name":zip_path.name,"bytes":size,"sha256":digest(zip_path)}]}
    manifest,manifest_path=split_release_asset.split_asset(zip_path,zip_path.parent)
    return {"mode":"split","manifest":manifest_path.name,"assets":manifest["parts"],
            "archive_sha256":manifest["archive"]["sha256"],"assembly":manifest["assembly"]}


def write_build_info(dest, inputs, build_id, created_utc, checkpoint_free=False):
    version,_ = read_portal_version()
    info={
        'schema_version':1,'build_id':build_id,'created_utc':created_utc,'portal_version':version,
        'runtime_baseline':'private Python 3.8.20 x64 / CUDA 11.8 dependency set','dot_baseline':'audited local DOT source snapshot',
        'inputs':{name:'<machine-local input omitted>' for name,value in sorted(inputs.items()) if value is not None},
        'layout':['runtime/python.exe','vendor/dot/src/dot','vendor/fluxrefine/rc3'],
        'distribution_class':'PUBLIC_CORE_CANDIDATE' if checkpoint_free else 'PRIVATE_REFERENCE',
        'checkpoint_free':bool(checkpoint_free),
        'notes':'Private non-commercial portable build. See THIRD-PARTY.txt for license and provenance restrictions.'
    }
    (dest/'engine'/'portable-build.json').write_text(json.dumps(info,indent=2),encoding='utf-8')

def add_tree_zip(tree, zip_path):
    if zip_path.exists(): zip_path.unlink()
    with zipfile.ZipFile(str(zip_path),'w',zipfile.ZIP_DEFLATED,compresslevel=6,allowZip64=True) as z:
        for p in sorted(tree.rglob('*')):
            if p.is_file(): z.write(str(p),'FLUXFORM/'+p.relative_to(tree).as_posix())

def verify_genesis_assets(dest):
    """FLUX//GENESIS portraits must ship byte-exact; the rights ledger pins their SHA-256."""
    rows=json.loads((ROOT/'docs'/'sanctum'/'ARTIFACT_RIGHTS.json').read_text(encoding='utf-8'))['artifacts']
    errors=[]
    portraits=[row for row in rows if row.get('kind')=='synthetic-portrait']
    if len(portraits)!=4: errors.append('genesis: expected 4 rights-ledger portraits, found %d' % len(portraits))
    for row in portraits:
        target=dest/'assets'/'identities'/'genesis'/Path(row['artifact']).name
        if not target.is_file(): errors.append('genesis: missing shipped portrait %s' % target.name)
        elif digest(target)!=row['sha256']: errors.append('genesis: %s sha256 does not match the rights ledger' % target.name)
    return errors

CONFIG_SCHEMA = 1
CONFIG_INPUT_KEYS = {'runtime','dot','models','rc3','demo_avatar','voice_python','voice_venv','voice_host','voice_worker'}
CONFIG_OUTPUT_KEYS = {'app','dest','zip','voice_tree','voice_zip'}
REQUIRED_INPUTS = ('runtime','dot','models','rc3')

def load_config(path):
    try:
        text=path.read_text(encoding='utf-8')
    except OSError as error:
        raise SystemExit('error: cannot read build config %s: %s' % (path,error))
    try:
        data=json.loads(text)
    except ValueError as error:
        raise SystemExit('error: build config %s is not valid JSON: %s' % (path,error))
    if not isinstance(data,dict):
        raise SystemExit('error: build config %s must contain a JSON object' % path)
    if data.get('schema_version')!=CONFIG_SCHEMA:
        raise SystemExit('error: build config %s has unsupported schema_version %r (expected %d)' % (path,data.get('schema_version'),CONFIG_SCHEMA))
    allowed={'schema_version','_comment','inputs','outputs'}
    unknown=sorted(set(data)-allowed)
    if unknown:
        raise SystemExit('error: build config %s has unknown top-level keys: %s' % (path,', '.join(unknown)))
    for section,keys in (('inputs',CONFIG_INPUT_KEYS),('outputs',CONFIG_OUTPUT_KEYS)):
        value=data.get(section,{})
        if value is None: value={}
        if not isinstance(value,dict):
            raise SystemExit('error: build config %s: "%s" must be an object' % (path,section))
        unknown=sorted(set(value)-keys)
        if unknown:
            raise SystemExit('error: build config %s: unknown %s keys: %s' % (path,section,', '.join(unknown)))
        for name,entry in value.items():
            if entry is not None and not isinstance(entry,str):
                raise SystemExit('error: build config %s: %s.%s must be a string or null' % (path,section,name))
    return data

def resolve_path(value):
    if value is None: return None
    path=Path(value)
    return path if path.is_absolute() else (ROOT/path)

def preflight(inputs):
    errors=[]
    runtime=inputs['runtime']
    if not runtime.is_dir():
        errors.append('runtime: directory does not exist: %s' % runtime)
    elif not (runtime/'python.exe').is_file():
        errors.append('runtime: python.exe not found in %s' % runtime)
    dot=inputs['dot']
    if not dot.is_dir():
        errors.append('dot: directory does not exist: %s' % dot)
    else:
        for rel in ('src/dot','scripts/camtrix_launch.py','scripts/neotrix_launch.py','run_omnitrix.bat','LICENSE','configs/simswap.aesthetrix.yaml'):
            if not (dot/rel).exists():
                errors.append('dot: required input missing: %s' % (dot/rel))
    models=inputs['models']
    if inputs.get('core_mode'):
        pass  # checkpoint-free core candidates neither require nor accept bundled model inputs
    elif not models.is_dir():
        errors.append('models: directory does not exist: %s' % models)
    else:
        for rel in MODEL_FILES:
            if not (models/rel).is_file():
                errors.append('models: required model file missing: %s' % (models/rel))
    rc3=inputs['rc3']
    if not rc3.is_dir():
        errors.append('rc3: directory does not exist: %s' % rc3)
    else:
        for name in ('README.txt','source_hashes.json','update_hashes.json','restricted_gpen_hashes.json'):
            if not (rc3/name).is_file():
                errors.append('rc3: required file missing: %s' % (rc3/name))
        if not (rc3/'updates').is_dir():
            errors.append('rc3: updates directory missing: %s' % (rc3/'updates'))
    app=inputs['app']
    if not app.is_dir():
        errors.append('app: GUI staging directory does not exist: %s (run Build.ps1 first)' % app)
    elif not (app/'FLUXFORM.exe').is_file():
        errors.append('app: FLUXFORM.exe not found in %s (run Build.ps1 first)' % app)
    demo=inputs.get('demo_avatar')
    if demo is not None and not demo.is_file():
        errors.append('demo_avatar: file does not exist: %s' % demo)
    _, version_errors = read_portal_version()
    errors.extend(version_errors)
    return errors

def main():
    ap=argparse.ArgumentParser(description='Build the relocatable FLUXFORM Windows x64 portable tree and ZIP. Input paths come from packaging/portable-build.config.json (see portable-build.config.example.json); there are no machine-local fallback defaults. CLI arguments override config values.')
    ap.add_argument('--config',type=Path,default=None,help='build config path (default: packaging/portable-build.config.json)')
    ap.add_argument('--runtime',type=Path,default=None)
    ap.add_argument('--dot',type=Path,default=None)
    ap.add_argument('--models',type=Path,default=None)
    ap.add_argument('--rc3',type=Path,default=None)
    ap.add_argument('--demo-avatar',type=Path,default=None)
    ap.add_argument('--voice-python',type=Path,default=None,help='base Python installation for the optional VOXTRIX runtime')
    ap.add_argument('--voice-venv',type=Path,default=None,help='voice dependency venv whose site-packages are merged into the portable runtime')
    ap.add_argument('--voice-host',type=Path,default=None,help='built voxtrix-host.exe')
    ap.add_argument('--voice-worker',type=Path,default=None,help='complete voxtrix worker directory')
    ap.add_argument('--no-voice',action='store_true',help='do not build the optional VOXTRIX add-on even when voice inputs are configured')
    ap.add_argument('--core',action='store_true',help='build a checkpoint-free PUBLIC_CORE candidate: no inference model files are copied or required')
    ap.add_argument('--app',type=Path,default=None)
    ap.add_argument('--dest',type=Path,default=None,help='artifact tree destination (default: artifacts/candidates/<build-id>/FLUXFORM)')
    ap.add_argument('--zip',type=Path,default=None,help='zip output path (default: beside the artifact tree in the candidate directory)')
    ap.add_argument('--no-zip',action='store_true')
    ap.add_argument('--overwrite',action='store_true',help='allow replacing an existing destination; without this flag the build refuses to touch any existing tree')
    args=ap.parse_args()
    config_path=args.config if args.config is not None else Path(__file__).resolve().parent/'portable-build.config.json'
    config={}
    if config_path.is_file():
        config=load_config(config_path)
    elif args.config is not None:
        raise SystemExit('error: build config not found: %s' % config_path)
    cfg_inputs=config.get('inputs') or {}
    cfg_outputs=config.get('outputs') or {}
    inputs={
        'runtime':resolve_path(str(args.runtime)) if args.runtime is not None else resolve_path(cfg_inputs.get('runtime')),
        'dot':resolve_path(str(args.dot)) if args.dot is not None else resolve_path(cfg_inputs.get('dot')),
        'models':resolve_path(str(args.models)) if args.models is not None else resolve_path(cfg_inputs.get('models')),
        'rc3':resolve_path(str(args.rc3)) if args.rc3 is not None else resolve_path(cfg_inputs.get('rc3')),
        'demo_avatar':resolve_path(str(args.demo_avatar)) if args.demo_avatar is not None else resolve_path(cfg_inputs.get('demo_avatar')),
        'voice_python':resolve_path(str(args.voice_python)) if args.voice_python is not None else resolve_path(cfg_inputs.get('voice_python')),
        'voice_venv':resolve_path(str(args.voice_venv)) if args.voice_venv is not None else resolve_path(cfg_inputs.get('voice_venv')),
        'voice_host':resolve_path(str(args.voice_host)) if args.voice_host is not None else resolve_path(cfg_inputs.get('voice_host')),
        'voice_worker':resolve_path(str(args.voice_worker)) if args.voice_worker is not None else resolve_path(cfg_inputs.get('voice_worker')),
        'app':resolve_path(str(args.app)) if args.app is not None else resolve_path(cfg_outputs.get('app')),
        'voice_tree':resolve_path(cfg_outputs.get('voice_tree')),
        'voice_zip':resolve_path(cfg_outputs.get('voice_zip')),
        'dest':resolve_path(str(args.dest)) if args.dest is not None else resolve_path(cfg_outputs.get('dest')),
        'zip':resolve_path(str(args.zip)) if args.zip is not None else resolve_path(cfg_outputs.get('zip')),
    }
    now=datetime.datetime.now(datetime.timezone.utc)
    build_id=now.strftime(('core-win64-' if args.core else 'portable-win64-')+'%Y%m%dT%H%M%SZ')
    created_utc=now.replace(tzinfo=None).isoformat(timespec='seconds')+'Z'
    if inputs['app'] is None: inputs['app']=ROOT/'dist'/'HEARTLINK'/'FLUXFORM'
    if inputs['dest'] is None: inputs['dest']=ROOT/'artifacts'/'candidates'/build_id/'FLUXFORM'
    if inputs['zip'] is None: inputs['zip']=inputs['dest'].parent/'FLUXFORM-Portable-Win64.zip'
    if inputs['voice_tree'] is None: inputs['voice_tree']=inputs['dest'].parent/'VOXTRIX-Addon'/'FLUXFORM'
    if inputs['voice_zip'] is None: inputs['voice_zip']=inputs['dest'].parent/'FLUXFORM-VOXTRIX-Addon-Win64.zip'
    if args.no_voice:
        for name in ('voice_python','voice_venv','voice_host','voice_worker'):
            inputs[name]=None
    if args.core:
        for name in ('voice_python','voice_venv','voice_host','voice_worker'):
            inputs[name]=None
    voice_values=[inputs[name] for name in ('voice_python','voice_venv','voice_host','voice_worker')]
    voice_enabled=any(value is not None for value in voice_values)
    if voice_enabled and any(value is None for value in voice_values):
        missing_voice=[name for name in ('voice_python','voice_venv','voice_host','voice_worker') if inputs[name] is None]
        raise SystemExit('error: voice add-on inputs are incomplete; missing: %s\n'
            'configure every voice input or pass --no-voice for a base-only build' % ', '.join(missing_voice))
    missing=[name for name in REQUIRED_INPUTS if inputs[name] is None]
    if missing:
        raise SystemExit('error: required build inputs are not configured: %s\n'
            'supply them in packaging/portable-build.config.json (see portable-build.config.example.json)\n'
            'or pass --%s on the command line. There are no machine-local fallback defaults.'
            % (', '.join(missing),missing[0].replace('_','-')))
    inputs['core_mode']=bool(args.core)
    errors=preflight(inputs)
    if errors:
        raise SystemExit('error: build input preflight failed (%d problem%s):\n  %s'
            % (len(errors),'' if len(errors)==1 else 's','\n  '.join(errors)))
    app,dest,zip_path=inputs['app'],inputs['dest'],inputs['zip']
    if dest.resolve()==app.resolve():
        raise SystemExit('error: dest must differ from app staging directory: %s' % dest)
    if dest.exists() and not args.overwrite:
        raise SystemExit('error: destination already exists: %s\n'
            'the builder never overwrites an existing candidate; use a fresh destination or pass --overwrite deliberately' % dest)
    print('effective build configuration:')
    print('  config file  %s' % (config_path if config_path.is_file() else '(none; CLI/defaults only)'))
    for name in ('runtime','dot','models','rc3','demo_avatar','app','dest','zip','voice_python','voice_venv','voice_host','voice_worker','voice_tree','voice_zip'):
        print('  %-12s %s' % (name,inputs.get(name)))
    print('  voice add-on  %s' % ('enabled' if voice_enabled else 'not requested'))
    sys.stdout.flush()
    pins,pins_sha256=load_model_pins()
    print('verifying pinned checkpoint inputs...')
    sys.stdout.flush()
    if args.core:
        model_records,pin_errors=[],[]
        print('core mode: checkpoints are user-acquired dependencies and are excluded from this artifact')
    else:
        model_records,pin_errors=verify_model_pins(inputs['models'],pins)
    if pin_errors:
        raise SystemExit('error: pinned checkpoint verification failed (%d problem%s):\n  %s\n'
            'the artifact can never pass runtime model-integrity validation with these inputs.'
            % (len(pin_errors),'' if len(pin_errors)==1 else 's','\n  '.join(pin_errors)))
    print('verifying audited DOT/RC3 source pins...')
    sys.stdout.flush()
    source_errors=verify_source_pins(inputs['dot'],inputs['rc3'],include_restoration=not args.core)
    if source_errors:
        raise SystemExit('error: audited source-pin verification failed (%d problem%s):\n  %s\n'
            'runtime staging re-verifies these pins on every launch, so the artifact would fail-closed for every user.'
            % (len(source_errors),'' if len(source_errors)==1 else 's','\n  '.join(source_errors)))
    if dest.exists(): shutil.rmtree(str(dest))
    dest.parent.mkdir(parents=True,exist_ok=True)
    try:
        copytree(app,dest)
        # The development app staging directory is also a live workspace.
        # Vendor, runtime, repair and any locally installed voice payload are
        # never inherited; the audited inputs below repopulate the first three
        # and VOXTRIX remains a separately validated add-on archive.
        clean_inherited_app_payload(dest)
        # The app staging directory is also a development-run directory. Mutable
        # user state must never cross into a release candidate, even when this
        # workspace is the only available checkout.
        for rel in ('identities','faces','profiles','recordings','settings','diagnostics'):
            shutil.rmtree(str(dest/rel),ignore_errors=True)
            (dest/rel).mkdir(exist_ok=True)
            (dest/rel/'README.txt').write_text('This folder is generated locally by FLUXFORM for user-controlled data. It is intentionally empty in release archives.\r\n',encoding='utf-8')
        neutral=app/'profiles'/'Neutral.json'
        if neutral.is_file(): shutil.copy2(str(neutral),str(dest/'profiles'/'Neutral.json'))
        print('copying private runtime...')
        sys.stdout.flush()
        copy_runtime(inputs['runtime'],dest/'runtime')
        print('copying DOT, RC3 and required models...')
        sys.stdout.flush()
        copy_dot(inputs['dot'],dest/'vendor'/'dot',None if args.core else inputs['models'],
                 include_restoration=not args.core)
        copy_rc3(inputs['rc3'],dest/'vendor'/'fluxrefine'/'rc3')
        for rel in ('settings','diagnostics','repair','assets'):
            (dest/rel).mkdir(exist_ok=True)
        demo=inputs['demo_avatar']
        if demo is not None and demo.is_file(): shutil.copy2(demo,dest/'assets'/'demo-avatar.png')
        (dest/'assets'/'README.txt').write_text('ff-icon.png, ff-icon_bg.png and ff-icon.ico are the official FLUXFORM brand assets. assets/fonts/creature.ttf is the bundled Creature Display interface font; Prototype.txt beside it is its required upstream notice. identities/genesis/ holds the four FLUX//GENESIS — Generation I original synthetic portraits (GENESIS-AEON, GENESIS-LYRA, GENESIS-ORION, GENESIS-VESPER); they are verified by SHA-256 at startup. Replace identity imagery only with imagery you have consent to use.\r\n',encoding='utf-8')
        for rel in ('settings','diagnostics'):
            (dest/rel/'README.txt').write_text('This folder is generated locally by FLUXFORM. Do not share private settings, profiles or diagnostics.\r\n',encoding='utf-8')
        genesis_errors=verify_genesis_assets(dest)
        if genesis_errors: raise RuntimeError('; '.join(genesis_errors))
        write_build_info(dest,{'runtime':inputs['runtime'],'dot':inputs['dot'],'models':inputs['models'],'rc3':inputs['rc3'],'app':app},build_id,created_utc,checkpoint_free=args.core)
        print('hashing build inputs for provenance manifest...')
        sys.stdout.flush()
        provenance=input_provenance(inputs,config_path,pins,pins_sha256,model_records)
        (dest/'engine'/'build-input-manifest.json').write_text(json.dumps(provenance,indent=2),encoding='utf-8')
        build_repair_payload(dest)
        manifest=[]
        for p in sorted(dest.rglob('*')):
            if p.is_file(): manifest.append({'path':p.relative_to(dest).as_posix(),'size':p.stat().st_size,'sha256':digest(p)})
        (dest/'engine'/'file-manifest.json').write_text(json.dumps({'schema_version':1,'files':manifest},separators=(',',':')),encoding='utf-8')
    except Exception as error:
        # A partial candidate is artifact sprawl, not evidence: the failure
        # message above is the diagnostic. Only trees this invocation created
        # or deliberately replaced are removed.
        shutil.rmtree(str(dest),ignore_errors=True)
        raise SystemExit('error: build failed and the partial tree was removed: %s' % error)
    print('files',len(manifest),'uncompressed MiB',round(sum(x['size'] for x in manifest)/2**20,1))
    zip_info=None
    if not args.no_zip:
        print('writing zip...')
        sys.stdout.flush()
        add_tree_zip(dest,zip_path)
        zip_info={'name':zip_path.name,'size':zip_path.stat().st_size,'sha256':digest(zip_path)}
        print(str(zip_path),round(zip_path.stat().st_size/2**20,1),'MiB')
    voice_meta=None
    if voice_enabled:
        print('building optional VOXTRIX add-on...')
        sys.stdout.flush()
        version,_=read_portal_version()
        voice_inputs={name:inputs[name] for name in ('voice_python','voice_venv','voice_host','voice_worker')}
        voice_meta=build_voxtrix_addon.build_addon(voice_inputs,inputs['voice_tree'],inputs['voice_zip'],
            build_id,version,not args.no_zip)
        (dest.parent/'voice-addon.json').write_text(json.dumps(voice_meta,indent=2)+'\n',encoding='utf-8')
        print('voice add-on files',voice_meta['file_count'],'uncompressed MiB',round(voice_meta['total_bytes']/2**20,1))
        if voice_meta.get('zip'):
            print(str(inputs['voice_zip']),round(voice_meta['zip']['size']/2**20,1),'MiB')
    distribution={'base':None,'voice_addon':None,'github_asset_limit_bytes':split_release_asset.GITHUB_ASSET_LIMIT}
    if zip_info is not None:
        audit_release_zip(zip_path)
        distribution['base']=distribution_record(zip_path)
    if voice_meta is not None and voice_meta.get('zip'):
        voice_zip_path=inputs['voice_zip']
        audit_release_zip(voice_zip_path)
        distribution['voice_addon']=distribution_record(voice_zip_path)
    candidate={'schema_version':1,'build_id':build_id,'created_utc':created_utc,
        'builder_version':BUILDER_VERSION,'artifact_tree':dest.name,'zip':zip_info,
        'distribution_class':'PUBLIC_CORE_CANDIDATE' if args.core else 'PRIVATE_REFERENCE',
        'checkpoint_free':bool(args.core),
        'status':'unvalidated','validation':{},
        'voice_addon':voice_meta,
        'distribution':distribution,
        'manifests':{'build':dest.name+'/engine/portable-build.json',
                     'inputs':dest.name+'/engine/build-input-manifest.json',
                     'files':dest.name+'/engine/file-manifest.json'}}
    (dest.parent/'candidate.json').write_text(json.dumps(candidate,indent=2),encoding='utf-8')
    print('candidate:',str(dest.parent))
    print(str(dest))
if __name__=='__main__': main()
