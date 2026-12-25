"""Compile the server-only COA task adapter against the installed 26.4 libraries.
Run from the server root with a private staging directory holding ecj.jar and ResidentActions.java.
"""
import hashlib, json, os, subprocess, sys, zipfile
from pathlib import Path

def installed(identifier,version):
    matches=[]
    for path in Path('mods').glob('*.jar'):
        with zipfile.ZipFile(path) as src:
            if 'fabric.mod.json' not in src.namelist():
                continue
            meta=json.loads(src.read('fabric.mod.json'))
            if meta.get('id')==identifier and meta.get('version')==version:
                matches.append(path)
    if len(matches)!=1:
        raise RuntimeError(f'Expected one {identifier} {version} jar')
    return matches[0]

def build(stage):
    classes=stage/'resident-classes'
    classes.mkdir(exist_ok=True)
    with zipfile.ZipFile('mods/gugle-carpet-addition-v2.12.11+build.107.jar') as src:
        api=stage/'gca-api.jar'
        api.write_bytes(src.read('META-INF/jars/gugle-carpet-addition-mc26.4-v2.12.11+build.107.jar'))
    jars=[Path('versions/26.4/server-26.4.jar'),Path('mods/fabric-carpet-26.4+v261209.jar'),
          installed('carpet-org-addition','1.47.0'),api]
    for tree in ('libraries','fabric-26.4/libraries','.fabric/processedMods'):
        jars.extend(Path(tree).rglob('*.jar'))
    cp=os.pathsep.join(str(p.resolve()) for p in jars)
    subprocess.run(['./java25/bin/java','-jar',stage/'ecj.jar','-25','-proc:none','-encoding','UTF-8',
                    '-cp',cp,'-d',classes,stage/'ResidentActions.java'],check=True)
    meta=dict(schemaVersion=1,id='resident_actions',version='1.0.0',name='Resident Actions',
              environment='server',entrypoints={'server':['mc.resident.ResidentActions']},
              depends={'minecraft':'26.4','carpet':'*','carpet-org-addition':'*','gca':'*',
                       'fabric-lifecycle-events-v1':'*'})
    out=stage/'resident_actions-1.0.0.jar'
    with zipfile.ZipFile(out,'w',zipfile.ZIP_DEFLATED) as dst:
        dst.writestr('fabric.mod.json',json.dumps(meta))
        for name in ('ResidentActions','ResidentActions$Task'):
            entry='mc/resident/'+name+'.class'
            dst.write(classes/entry,entry)
    print(out.name,hashlib.sha256(out.read_bytes()).hexdigest(),flush=True)

if __name__ == '__main__':
    build(Path(sys.argv[1]).resolve())
