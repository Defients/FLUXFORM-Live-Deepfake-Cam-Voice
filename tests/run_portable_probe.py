import json, struct, subprocess, sys, time
from pathlib import Path

root = Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path.cwd().resolve()
mode = sys.argv[2] if len(sys.argv)>2 else 'portable-check'
validation_mode = sys.argv[3] if len(sys.argv)>3 else 'full'
py = root/'runtime'/'python.exe'
cmd = [str(py),'-I','-B',str(root/'engine'/'portal_worker.py'),mode,
       '--source',str(root/'vendor'/'dot'/'src'/'dot'),'--rc3',str(root/'vendor'/'fluxrefine'/'rc3'),
       '--width','1280','--height','720','--gpen','35']
if mode in ('engine-probe','replace'):
    cmd += ['--session-dir',str(root/'diagnostics'/('probe-session-'+str(int(time.time()))))]
p = subprocess.Popen(cmd,cwd=str(root),stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
out,err=p.communicate(timeout=180)
pos=0; result=None
while pos+9<=len(out):
    kind,rev,count=struct.unpack_from('<BII',out,pos); pos+=9
    payload=out[pos:pos+count]; pos+=count
    if kind in (3,5):
        try: result=json.loads(payload.decode('utf-8'))
        except Exception: result={'raw':payload[:2000].decode('utf-8','replace')}
print('exit',p.returncode,'mode',mode)
print(json.dumps(result,indent=2,sort_keys=True)[:20000] if result else 'NO QUERY PACKET')
if err: print('stderr:',err.decode('utf-8','replace')[-4000:])
verdict_ok = True
if mode in ('portable-check','portable-repair') and isinstance(result,dict):
    status = result.get('summary',{}).get('status')
    verdict_ok = status == 'passed' or (validation_mode == 'core' and status == 'passed_with_warnings')
    print('validation verdict:', status, '(mode ' + validation_mode + ')')
sys.exit(0 if p.returncode==0 and result and verdict_ok else 1)
