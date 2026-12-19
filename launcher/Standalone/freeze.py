"""Build a locked download list from the tested 26.4 Windows x64 distribution. No game data."""
import sys,hashlib,gzip,json
from pathlib import Path as P
src=P(sys.argv[1])
target=P(__file__).resolve().parent/'windows.lock.gz'
m,f,j=[json.loads((src/(name+'.json')).read_bytes()) for name in ('mc','fabric','jre')]
assert m['id']=='26.4' and m['assetIndex']['id']=='36' and m['javaVersion']['majorVersion']==25
assert f['inheritsFrom']==m['id'] and f['mainClass']=='net.fabricmc.loader.impl.launch.knot.KnotClient'
assert f['arguments']['jvm']==['-XX:+UnlockDiagnosticVMOptions', '-XX:-UseBASE64Intrinsics', '-DFabricMcEmu= net.minecraft.client.main.Main ']
lines=[]
def add(path,h,url='-',size=None):
    if size==None:
        b=(src/path).read_bytes()
        assert hashlib.new('sha1' if len(h)==40 else 'sha256',b).hexdigest()==h,path
        h=hashlib.sha256(b).hexdigest()
        size=len(b)
    lines.append('|'.join([path,str(size),h,url]))
for x in f['libraries']:
    group,artifact,version=x['name'].split(':')
    path=group.replace('.','/')+'/'+artifact+'/'+version+'/'+artifact+'-'+version+'.jar'
    if artifact=='fabric-loader':assert version=='0.20.1'
    add('lib/'+path,x.get('sha1','d0c5a082e07410aaff9de7ab196aa6b4236002870f9ba3ad5c1260fcce5110ad'),x['url']+path)
for x in m['libraries']:
    if 'natives-' in x['name'] and not x['name'].endswith('natives-windows'):continue
    if 'rules' in x and not any(k.get('os',{}).get('name')=='windows' and k['action']=='allow' for k in x['rules']):continue
    a=x['downloads']['artifact']
    add('lib/'+a['path'],a['sha1'],a['url'])
for path,a in [('client.jar',m['downloads']['client']),('assets/indexes/36.json',m['assetIndex'])]:
    add(path,a['sha1'],a['url'])
a=j[0]['binary']['package']
add('runtime.zip',a['checksum'],a['link'],a['size'])
for path in sorted((src/'java').rglob('*')):
    if path.is_file():add(path.relative_to(src).as_posix(),hashlib.sha256(path.read_bytes()).hexdigest())
for a in json.loads((src/'assets/indexes/36.json').read_bytes())['objects'].values():
    h=a['hash']; suffix=h[:2]+'/'+h
    add('assets/objects/'+suffix,h,'https://resources.download.minecraft.net/'+suffix,a['size'])
assert len(set(x.split('|')[0] for x in lines))==len(lines)
target.write_bytes(gzip.compress(('\n'.join(lines)+'\n').encode(),mtime=0))
print(len(lines),target.stat().st_size)
