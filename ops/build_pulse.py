"""Run in the matching isolated Fabric instance after the first launch."""
import json, os, subprocess, sys, zipfile
from pathlib import Path

src=Path(__file__).resolve().parent
out=src/'classes'
out.mkdir(exist_ok=True)
classpath=[Path('versions/26.4/server-26.4.jar')]
for tree in ['fabric-26.4/libraries','libraries','.fabric/processedMods']:
    classpath.extend(Path(tree).rglob('*.jar'))
java,ecj=sys.argv[1:3]
subprocess.run([java,'-jar',ecj,'-25','-proc:none','-encoding','UTF-8','-d',str(out),
                '-cp',os.pathsep.join(map(str,classpath)),src/'Pulse.java',src/'ChunkTimer.java'],check=True)
meta=dict(schemaVersion=1,id='friendsmc_pulse',version='1.0.0',name='FriendsMC Pulse',environment='server',
          entrypoints={'server':['xyz.friendsmc.pulse.Pulse']}, mixins=['friendsmc-pulse.mixins.json'],
          depends={'minecraft':'26.4','fabric-api':'*'})
mixins={'required':True,'package':'xyz.friendsmc.pulse.mixin','compatibilityLevel':'JAVA_25',
        'mixins':['ChunkTimer'],'injectors':{'defaultRequire':1}}
with zipfile.ZipFile(src/'friendsmc-pulse-1.0.0.jar','w',zipfile.ZIP_DEFLATED) as z:
    z.writestr('fabric.mod.json',json.dumps(meta))
    z.writestr('friendsmc-pulse.mixins.json',json.dumps(mixins))
    for f in out.rglob('*.class'):
        z.write(f,f.relative_to(out))
