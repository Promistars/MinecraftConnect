from pathlib import Path as P
from ore_pack import write_pack
import os,sys,json,zipfile,subprocess,tempfile,hashlib
app=P(__file__).resolve().parent
g=P(sys.argv[1]).resolve()
ecj=P(sys.argv[2]).resolve()
assert hashlib.sha256(ecj.read_bytes()).hexdigest()=='3f3b20eb897228435ed74d7f15de7a2ca637af3156a46e1000a61230bde70562'
lib=list((g/'lib').rglob('*.jar'))
j=next((g/'java').rglob('java.exe'))
cp=os.pathsep.join(map(str,[g/'client.jar',*lib]))
def run(args):subprocess.run(list(map(str,args)),check=True)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def make(path,package,names,identity,java_files,extra=None):
 classes=s/(identity+'-classes');classes.mkdir(exist_ok=True)
 run([j,'-jar',ecj,'-25','-proc:none','-encoding','UTF-8','-cp',cp,'-d',classes,*java_files])
 meta=dict(schemaVersion=1,id=identity,version="1.0.0",environment="client",depends={'minecraft':'26.4'},mixins=[identity+'.mixins.json'])
 mixins=dict(required=True,package=package,compatibilityLevel="JAVA_25",client=names,injectors={'defaultRequire':1})
 if extra:extra(meta,mixins)
 with zipfile.ZipFile(path,'w',zipfile.ZIP_DEFLATED) as z:
  meta['entrypoints']={'client':['xyz.friendsmc.ore.OrePack']}
  write_pack(z)
  z.writestr('fabric.mod.json',json.dumps(meta));z.writestr(identity+'.mixins.json',json.dumps(mixins))
  for p in classes.rglob('*.class'):z.write(p,p.relative_to(classes))
 print(sha(path))
with tempfile.TemporaryDirectory() as folder:
 s=P(folder)
 api=P(sys.argv[3])
 with zipfile.ZipFile(api) as outer:
  deps=[]
  for name in outer.namelist():
   if name.startswith('META-INF/jars/') and name.endswith('.jar'):
    jar=s/P(name).name
    jar.write_bytes(outer.read(name))
    deps.append(jar)
 cp+=os.pathsep+os.pathsep.join(map(str,deps))
 make(app/'friendsmc-layers.jar','xyz.friendsmc.layers',['SkinProfileMixin','ProfileKeysMixin'],'friendsmc_layers',[app/'SkinProfileMixin.java',app/'ProfileKeysMixin.java',app/'OrePack.java'])