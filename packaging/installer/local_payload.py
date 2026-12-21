import hashlib,json,zipfile,sys
from pathlib import Path
p=Path(sys.argv[1]);o=Path(sys.argv[2]);o.mkdir(parents=True)
def require(test):
 if not test:raise ValueError("Unexpected local packaging input")

m=json.loads((p/'fluxform-acquisition-manifest.json').read_text())
require(m['product']['distribution_class']=='PRIVATE_REFERENCE')
m['mirrors']=[{'id':'local','kind':'file','base_url':o.as_uri()+'/'}]
m['install']['preserve_user_state']+=['voxtrix/voices/','chronotrix/jobs/']
for c in m['components']:
 for part in c['parts']:
  f=o/part['name']
  require(f.parent==o and f.name==part['name'])
  with (p/f.name).open('rb') as src,f.open('xb') as dst:
   digest=hashlib.sha256()
   while data:=src.read(1048576):
    digest.update(data);dst.write(data)
  require(digest.hexdigest()==part['sha256'] and f.stat().st_size==part['bytes'])
source=Path('dist/HEARTLINK/FLUXFORM/chronotrix')
target=o/'FLUXFORM-Render-Local.zip'
with zipfile.ZipFile(target,'x',zipfile.ZIP_DEFLATED,compresslevel=2) as z:
 for f in sorted(source.rglob('*')):
  n=f.relative_to(source)
  if n.parts[0]=='jobs' or not f.is_file() or '__pycache__' in n.parts or f.suffix in ('.pyc','.pyo'):continue
  require(n.parts[0] in {'runtime','checksubjects.py','dependency-inventory.json','media.py','README.md','requirements.txt','restyle.py','subjects.py','transform.py','worker.py'})
  if n.parts[0]!='runtime':
   f=Path('chronotrix')/n
   require(f.read_bytes()==(source/n).read_bytes())
  require(not f.is_symlink() and f.suffix.lower() not in {'.mp4','.pth.tar','.onnx','.wav','.ckpt','.safetensors','.log','.pem','.key'})
  z.write(f,'FLUXFORM/chronotrix/'+n.as_posix())
with zipfile.ZipFile(target) as z:
 require(z.testzip() is None)
 part=dict(name=target.name,bytes=target.stat().st_size,sha256=hashlib.sha256(target.read_bytes()).hexdigest())
 m['components'].append(dict(id='render',label='Local Render Studio',required=True,default_selected=True,archive=dict(**part,uncompressed_bytes=sum(x.file_size for x in z.infolist()),file_count=len(z.infolist())),parts=[part]))
print(part)
(o/'local.json').write_text(json.dumps(m,indent=2))
