"""Run from the Fabric server root with a private build directory and ECJ for Java 25.
Supply Construction.java, IdleView.java, IdleViewMixin.java and IdleViewTest.java in that directory.
No production files are replaced.
"""
import hashlib, json, os, subprocess, sys, zipfile
from pathlib import Path as P

if len(sys.argv)!=2:
    raise SystemExit("usage: build_idle_view.py BUILD_DIR")
d=P(sys.argv[1]).resolve()
j=P('java25/bin/java').resolve()
srv=P('versions/26.4/server-26.4.jar').resolve()
pack=('Construction.java','IdleView.java','IdleViewMixin.java','IdleViewTest.java')
def run(args, **kwargs):
    subprocess.run(list(map(str,args)), check=True, **kwargs)
def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()

classes=d/'classes';classes.mkdir(exist_ok=True)
lib=[srv,P('mods/fabric-carpet-26.4+v261209.jar').resolve()]
for name in ('libraries','fabric-26.4/libraries','.fabric/processedMods'):
 lib.extend(p.resolve() for p in P(name).rglob('*.jar'))
cp=os.pathsep.join(map(str,lib))
run([j,'-jar',d/'ecj.jar','-25','-proc:none','-encoding','UTF-8','-cp',cp,'-d',classes,*[d/n for n in pack]])
run([j,'-ea','-cp',str(classes)+':'+cp,'xyz.friendsmc.view.IdleViewTest'],cwd=d)
meta=dict(schemaVersion=1,id='friendsmc_idle_view',version='1.1.0',name='FriendsMC Idle View',environment='server',entrypoints={'server':['xyz.friendsmc.view.Construction']},mixins=['friendsmc-idle.mixins.json'],depends={'minecraft':'26.4','carpet':'*'})
mixin={'required':True,'package':'xyz.friendsmc.view.mixin','compatibilityLevel':'JAVA_25','mixins':['IdleViewMixin'],'injectors':{'defaultRequire':1}}
idle='friendsmc-idle-view-1.1.0.jar'
with zipfile.ZipFile(d/idle,'w',zipfile.ZIP_DEFLATED) as f:
 f.writestr('fabric.mod.json',json.dumps(meta))
 f.writestr('friendsmc-idle.mixins.json',json.dumps(mixin))
 for p in classes.rglob('*.class'):
  if p.name!='IdleViewTest.class' and p.is_relative_to(classes/'xyz/friendsmc/view'):f.write(p,p.relative_to(classes))
print(sha(d/idle))
