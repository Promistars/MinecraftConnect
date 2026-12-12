"""Exercise the real /mc authorization routes against a disposable database."""
import asyncio
import hashlib
import json
from pathlib import Path
import secrets
import shutil
import sqlite3
import sys
import tempfile
import time

from aiohttp import DummyCookieJar, web
from aiohttp.test_utils import TestClient, TestServer


async def run(src, temp):
    root = temp / 'mc-web'
    root.mkdir()
    for name in ('closet.py', 'community.py', 'p2p_probe.py', 'signed_skins.py', 'mc_web.py'):
        shutil.copyfile(src / name, root / name)
    (root / 'defaults').mkdir()
    sys.path.insert(0, str(root))
    import mc_web as server
    import closet as a
    import community
    assert a.HOME == temp and a.p2p_probe.ROOT == root and community.HOME == temp
    community.RECOVERY = temp / 'test-backup.json'
    (temp / 'fabric-console.log').touch()
    tokens = [secrets.token_hex(32) for _ in range(2)]
    names = ['SampleBuilder', 'DemoOwner']
    community.OWNER = names[1]
    with sqlite3.connect(temp / 'invites.sqlite3') as db:
        db.execute('CREATE TABLE invites(name TEXT, token TEXT, active INTEGER, code TEXT)')
        for name, token in zip(names, tokens):
            db.execute('INSERT INTO invites VALUES (?, ?, 1, NULL)',
                       (name, hashlib.sha256(token.encode()).hexdigest()))
    db.close()
    allowed = [dict(name=n, uuid=str(a.player_id(n))) for n in names]
    def whitelist(people):
        (temp / 'whitelist.json').write_text(json.dumps(people))
    whitelist(allowed)
    app = web.Application()
    app.router.add_post('/mc', server.control)
    app.router.add_get('/mc', server.game)
    browser = {'Origin': a.ORIGIN, 'X-FriendsMC-Action': '1', 'Sec-Fetch-Site': 'same-origin'}
    def tool(i=0):
        return {'Authorization': 'Bearer ' + tokens[i]}

    async with TestClient(TestServer(app), cookie_jar=DummyCookieJar()) as client:
        async def post(op, status, body='', headers=browser, cookies=None):
            r = await client.post('/mc?closet=' + op, data=body.encode(), headers=headers, cookies=cookies)
            await r.read()
            assert r.status == status, (op, status, r.status)
            return r

        async def begin(cookies=None):
            r = await post('begin', 200, cookies=cookies)
            v = await r.json()
            assert hashlib.sha256(v['secret'].encode()).hexdigest() == v['challenge']
            assert len(v['code']) == 6 and v['code'].isdigit() and v['ttl'] == 90
            assert 'no-store' in r.headers['Cache-Control']
            return v, {**(cookies or {}), **{k:b.value for k,b in r.cookies.items()}}

        await post('begin', 403, headers={})
        await post('begin', 403, headers={**browser, 'Origin': 'https://unrelated.invalid'})
        await post('begin', 403, headers={**browser, 'Sec-Fetch-Site':'cross-site'})
        assert (await client.get('/mc?closet=begin')).status == 405
        v, c = await begin()
        x = v['challenge']
        await post('approve', 401, x, {})
        await post('approve', 403, x, {**tool(), **browser})
        await post('confirm', 409, x, tool())
        assert await (await post('approve', 200, x, tool())).text() == v['code']
        await post('finish', 202, v['secret'], cookies=c)
        await post('confirm', 409, x, tool(1))
        await post('confirm', 204, x, tool())
        await post('approve', 409, x, tool())
        await post('finish', 410, x, cookies=c)
        await post('finish', 403, v['secret'])
        r = await post('finish', 200, v['secret'], cookies=c)
        assert (await r.json())['name'] == names[0]
        for key in [a.COOKIE, a.LINK_COOKIE]:
            assert r.cookies[key]['secure'] and r.cookies[key]['httponly']
            assert r.cookies[key]['samesite'] == 'Strict'
        paired = {a.LINK_COOKIE:r.cookies[a.LINK_COOKIE].value}
        session = {a.COOKIE:r.cookies[a.COOKIE].value}
        await post('finish', 410, v['secret'], cookies=c)
        assert (await client.get('/mc?hub=admin', cookies=session)).status == 403
        assert (await client.get('/mc?closet=list', cookies=paired)).status == 401
        assert (await client.get('/mc?closet=list', cookies=session)).status == 200
        print('First use, same browser, credentials, replay, CSRF and role checks passed')

        v, c = await begin(paired)
        await post('approve', 204, v['challenge'], tool())
        await post('finish', 200, v['secret'], cookies=c)
        v, c = await begin(paired)
        await post('approve', 200, v['challenge'], tool(1))
        await post('decline', 204, v['challenge'], tool(1))
        await post('finish', 403, v['secret'], cookies=c)
        v, c = await begin()
        a.links[v['challenge']].expires = time.monotonic() - 1
        await post('approve', 410, v['challenge'], tool())
        await post('finish', 410, v['secret'], cookies=c)
        v, c = await begin(paired)
        await post('approve', 204, v['challenge'], tool())
        whitelist(allowed[1:])
        await post('finish', 401, v['secret'], cookies=c)
        assert (await client.get('/mc?closet=list', cookies=session)).status == 401
        whitelist(allowed)
        print('Paired login, mismatch, denial, expiry, and whitelist revocation passed')

        old = await post('ticket', 200, headers=tool(1))
        key = await old.text()
        redeemed = await post('redeem', 200, key)
        await post('redeem', 401, key)
        assert (await redeemed.json())['name'] == names[1]
        auth = {a.COOKIE:redeemed.cookies[a.COOKIE].value}
        assert (await client.get('/mc?hub=admin', cookies=auth)).status == 200
        digest, expiry = a.sessions[auth[a.COOKIE]]
        a.sessions[auth[a.COOKIE]] = (digest, expiry-901)
        assert (await client.get('/mc?hub=admin', cookies=auth)).status == 403
        v, c = await begin({a.LINK_COOKIE:redeemed.cookies[a.LINK_COOKIE].value})
        await post('approve', 204, v['challenge'], tool(1))
        result = await post('finish', 200, v['secret'], cookies=c)
        assert (await client.get('/mc?hub=admin', cookies={
            a.COOKIE:result.cookies[a.COOKIE].value})).status == 200
        print('Legacy K shortcut, expiration of elevated privileges and renewal passed')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as directory:
        asyncio.run(run(Path(__file__).resolve().parents[1], Path(directory)))
