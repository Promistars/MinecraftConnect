"""Validate the client-only .mrpack against the tested JARs before signing."""
import base64
import hashlib
import io
import json
from pathlib import Path
import re
import sys
from urllib.parse import urlsplit
import zipfile


CONFIG = 'overrides/xaero/minimap/Multiplayer_127.0.0.1/config.txt'


def check(value, message):
    if not value:
        raise ValueError(message)


def b64(data):
    return base64.b64encode(data).decode('ascii')


def release(pack, archive, revision):
    check(0 < revision < 2147483647, 'Invalid revision')
    data = pack.read_bytes()
    check(len(data) <= 131072, 'Oversized .mrpack')
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        check(sorted(z.namelist()) == sorted(['modrinth.index.json', CONFIG]), 'Unexpected overrides')
        check(z.read(CONFIG) == b'teleportationEnabled:false\n', 'Check Xaero settings')
        index = json.loads(z.read('modrinth.index.json'))
    check(index['game'] == 'minecraft' and index['formatVersion'] == 1 and
          index['name'] == 'FriendsMC 26.4 Xaero' and
          index['dependencies'] == {'minecraft': '26.4', 'fabric-loader': '0.20.1'},
          'Wrong instance or loader')
    check(0 < len(index['files']) <= 128, 'Bad mod count')
    identities = {}
    ids = set()
    paths = set()
    with zipfile.ZipFile(archive) as jars:
        check(len(jars.namelist()) == len(set(jars.namelist())), 'Duplicate ZIP paths')
        for item in index['files']:
            path = item['path']
            check(re.fullmatch(r'mods/[A-Za-z0-9_][A-Za-z0-9._+ -]{0,150}\.jar', path)
                  and path.casefold() not in paths, path)
            paths.add(path.casefold())
            check(item['env']['client'] == 'required', path)
            url, = item['downloads']
            parts = urlsplit(url)
            check(parts.scheme == 'https' and parts.netloc == 'cdn.modrinth.com'
                  and parts.path.startswith('/data/') and not parts.query and not parts.fragment, url)
            check(0 < item['fileSize'] <= 67108864 and
                  jars.getinfo(path).file_size == item['fileSize'], path)
            raw = jars.read(path)
            check(hashlib.sha512(raw).hexdigest() == item['hashes']['sha512'] and
                  hashlib.sha1(raw).hexdigest() == item['hashes']['sha1'], path)
            with zipfile.ZipFile(io.BytesIO(raw)) as jar:
                mod = json.loads(jar.read('fabric.mod.json'))
            check(mod.get('environment') != 'server' and mod['id'] not in ids, path)
            check(re.fullmatch('[a-z][a-z0-9_-]{1,63}', mod['id']), path)
            identities[path] = mod['id']
            ids.add(mod['id'])
    check({'fabric-api', 'xaerominimap'} <= ids and 'immersiveminimaps' not in ids, 'Check required mods')
    check('tweakeroo' not in ids or 'malilib' in ids, 'Missing MaLiLib')
    check('immersiveoverlays' not in ids or 'asphodel_api' in ids, 'Missing Asphodel')
    names = json.dumps(identities, separators=(',', ':')).encode()
    return f'FriendsMC.ClientMods.1|{revision}|{b64(data)}|{b64(names)}'


if __name__ == '__main__':
    print(release(Path(sys.argv[1]), Path(sys.argv[2]), int(sys.argv[3])))
