"""Build the optional companion against a Java 25 Fabric 26.4 client and Chat Upgrade 2.4.0."""
from pathlib import Path
import json, os, subprocess, sys, tempfile, zipfile
from pixel_icons import bundled_icons

def build(runtime, compiler, chat, out):
    src = Path(__file__).resolve().parent
    with zipfile.ZipFile(chat) as srcjar:
        info = json.loads(srcjar.read('fabric.mod.json'))
        if (info['id'],info['version']) != ('chatupgrade','2.4.0'):
            raise ValueError('Chat Upgrade 2.4.0 required')
    java = next((runtime/'java').rglob('java.exe' if os.name=='nt' else 'java'))
    libraries = [runtime/'client.jar',chat,*sorted((runtime/'lib').rglob('*.jar'))]
    cp = os.pathsep.join(map(str,libraries))
    meta = dict(schemaVersion=1, id='chat_policy', name='Chat Policy', version='1.0.3', entrypoints={'preLaunch':['mc.chatstartup.DesktopClipboard']},
                environment='*', depends={'minecraft':'26.4','fabricloader':'>=0.20.1','java':'>=25'},
                suggests={'chatupgrade':'2.4.0'}, mixins=['chat_policy.mixins.json'])
    mixin = dict(required=True, package='mc.chatpolicy',compatibilityLevel='JAVA_25',
                 server=['ServerPolicy'],client=['ClientPolicy','HistoryScope','HistoryRecovery','ClientDefaults','ClipboardImages','ChatLabel','ChatTime','ChatInput','ChatPanel','ChatImages',
                 'EmojiList','EmojiFiles','EmojiFallback'],injectors={'defaultRequire':1})
    with tempfile.TemporaryDirectory(dir=out.parent) as folder:
        classes = Path(folder)
        sources = [src/(name+'.java') for name in mixin['server']+mixin['client']+['DesktopClipboard','PixelEmoji']]
        subprocess.run([java,'-jar',compiler,'-25','-encoding','UTF-8','-proc:none',
                        '-cp',cp,'-d',classes,*sources],check=True)
        with zipfile.ZipFile(out,'w') as jar:
            def add(path, data):
                jar.writestr(zipfile.ZipInfo(path),data,compress_type=zipfile.ZIP_DEFLATED)
            add('fabric.mod.json',json.dumps(meta))
            add('chat_policy.mixins.json',json.dumps(mixin))
            for name,data in bundled_icons():
                add(name,data)
            for p in sorted(classes.rglob('*.class')):
                add(p.relative_to(classes).as_posix(),p.read_bytes())

if __name__ == '__main__':
    build(*(Path(s).resolve() for s in sys.argv[1:]))
