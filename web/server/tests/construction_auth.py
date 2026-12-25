"""Exercise the real /mc authorization routes against a disposable database."""
import asyncio
import base64
import hashlib
import io
import json
from pathlib import Path
import secrets
import shutil
import sqlite3
import sys
import tempfile
import time
import zipfile

from aiohttp import DummyCookieJar, web
from aiohttp.test_utils import TestClient, TestServer


async def run(src, temp):
    root = temp / 'mc-web'
    root.mkdir()
    for name in ('closet.py', 'community.py', 'p2p_probe.py', 'signed_skins.py', 'mc_web.py','route_history.py','relay_meter.py','relay_worker.py'):
        shutil.copyfile(src / name, root / name)
    shutil.copytree(src / 'defaults', root / 'defaults')
    sys.path.insert(0, str(root))
    import community as server
    import closet as a
    import community
    import route_history as history
    assert a.HOME == temp and a.p2p_probe.ROOT == root and community.HOME == temp
    assert a.STORE.parent == community.DATA.parent == community.STATE.parent == temp
    community.RECOVERY = temp / 'test-backup.json'
    assert history.STATE == temp / 'friendsmc-state'
    history.STATE.mkdir()
    history.initialize()
    (temp / 'fabric-console.log').touch()
    tokens = [secrets.token_hex(32) for _ in range(2)]
    names = ['SampleBuilder', community.OWNER]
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
    app.router.add_post('/mc', server.handle)
    app.router.add_get('/mc', server.handle)

    browser = {'Origin': a.ORIGIN, 'X-FriendsMC-Action': '1', 'Sec-Fetch-Site': 'same-origin'}
    def tool(i=0):
        return {'Authorization': 'Bearer ' + tokens[i]}

    async with TestClient(TestServer(app), cookie_jar=DummyCookieJar()) as client:
        def session(i,ttl=43200):
            return {a.COOKIE:a.issue(a.sessions,hashlib.sha256(tokens[i].encode()).hexdigest(),ttl)}
        owner=session(1)
        normal=session(0)
        assert (await client.get('/mc?hub=admin',cookies=session(1,39602))).status==200
        assert (await client.get('/mc?hub=admin',cookies=session(1,39600))).status==403
        print('PASS 1 hour owner authorization boundary')
        body=dict(name=names[0],enabled=True,revision='')
        async def toggle(status=200,who=owner,headers=browser,**changes):
            r=await client.post('/mc?hub=construction',json={**body,**changes},headers=headers,cookies=who)
            assert r.status==status,(r.status,status,await r.text())
            if status==200:return (await r.json())['construction']
        await toggle(401,{})
        await toggle(403,normal)
        await toggle(403,session(1,39599))
        await toggle(403,headers={**browser,'Origin':'https://example.org'})
        await toggle(400,headers={'Origin':a.ORIGIN})
        await toggle(400,name='MissingUser')
        await toggle(400,name='../bad')
        await toggle(400,enabled=1)
        await toggle(400,extra=0)
        whitelist(allowed[1:])
        await toggle(400)
        whitelist(allowed)
        assert not (history.STATE/'construction.json').exists()
        first=await toggle()
        assert not first['synced'] and not first['fresh']
        await toggle(409,enabled=False)
        both=await toggle(name=names[1],revision=first['revision'])
        assert all(x['enabled'] for x in both['players'])
        community.write(history.STATE/'keeper.json',dict(pid=1234,ready=True))
        report=dict(pid=1234,revision=both['revision'],at=int(time.time()),players={allowed[0]['uuid']:dict(view=20,readyChunks=1225)})
        community.write(history.STATE/'construction-status.json',report)
        r=await client.get('/mc?hub=admin',cookies=normal)
        assert r.status==403
        r=await client.get('/mc?hub=admin',cookies=owner)
        record=(await r.json())['construction']
        assert record['synced'] and next(x for x in record['players'] if x['name']==names[0])['live']['readyChunks']==1225
        community.write(history.STATE/'construction-status.json',{**report,'at':0})
        assert not community.administration()['construction']['fresh']
        community.write(history.STATE/'construction-status.json',{**report,'pid':1235})
        assert not community.administration()['construction']['fresh']
        after=await toggle(enabled=False,revision=both['revision'])
        assert [p['name'] for p in after['players'] if p['enabled']]==[names[1]]
        # Isolated test: the game consumes a single message after a successful backup.
        async def request_level(status=200,cookie=owner,headers=browser,**kw):
            r=await client.post('/mc?hub=role',json=dict({'name':names[0],'change':'level2','before':0},**kw),headers=headers,cookies=cookie)
            assert r.status==status,(r.status,await r.text())
            if status==200:return (await r.json())['roleJob']
        async def panel():
            r=await client.get('/mc?hub=player-settings',cookies=owner)
            assert r.status==200
            return await r.json()
        for cookie,status in [({},401),(normal,403),(session(1,39599),403)]:
            await request_level(status,cookie)
            assert (await client.get('/mc?hub=player-settings',cookies=cookie)).status==status
        await request_level(403,headers={**browser,'Origin':'https://example.org'})
        await request_level(400,name=names[1])
        await request_level(400,change='level4')
        await request_level(409,before=2)
        def pulse():
            community.write(history.STATE/'keeper.json',dict(pid=1234,ready=True,at=int(time.time())))
            community.write(history.STATE/'pulse.json',dict(at=int(time.time()),players={}))
        pulse()
        config=community.construction_choice()
        community.write(history.STATE/'construction-status.json',dict(pid=1234,at=int(time.time()),revision=config['revision'],players={}))
        m=(await panel())['construction']
        assert m['synced'] and any(e['enabled'] and e['online'] is False and not e['live'] for e in m['players'])
        old=dict(state='ready',records=[dict(snapshot='old',at=1)],requested=0,completed=0,updated=int(time.time()),restoreEnabled=True)
        def backup(**opts):community.write(community.RECOVERY,{**old,**opts})
        backup()
        stamp=history.STATE/'backup.request'
        cmd=history.STATE/'roles.pending'
        outcome=history.STATE/'roles.result'
        ops=temp/'ops.json'
        community.write(ops,[])
        assert (await request_level())['step']=='backup'
        requested=stamp.stat().st_mtime_ns//1000000
        assert requested and (await request_level())['step']=='backup'
        assert stamp.stat().st_mtime_ns//1000000==requested
        await request_level(409,change='level3')
        assert not (await panel())['people'][0]['level'] and not cmd.exists()
        assert not community.backup_view()['canRestore']
        backup(requested=requested,completed=requested)
        await asyncio.sleep(1.15)
        assert not cmd.exists() and community.role_busy()
        def done(n):
            backup(requested=n,completed=n,records=[dict(snapshot='new',at=int(time.time()))])
        done(requested)
        async def ack(change,level):
            for _ in range(100):
                if cmd.exists():break
                await asyncio.sleep(.04)
            assert cmd.exists(),community.role_job
            key,user,task=cmd.read_text().split()
            assert user==names[0] and task==change
            cmd.unlink()
            community.write(ops,[dict(**allowed[0],level=level)] if level else [])
            community.write(outcome,(key+' ok').encode())
            await asyncio.wait_for(community.role_worker,3)
            fields=await panel()
            assert fields['roleJob']['step']=='done',fields
            assert next(i for i in fields['people'] if i['name']==user)['level']==level
        await ack('level2',2)
        assert (await request_level(before=2,change='level0'))['step']=='applying'
        await ack('level0',0)
        assert stamp.stat().st_mtime_ns//1000000==requested
        backup()
        await request_level()
        n=stamp.stat().st_mtime_ns//1000000
        backup(requested=n,state='failed')
        await asyncio.wait_for(community.role_worker,4)
        assert community.role_job['step']=='failed' and not cmd.exists()
        backup()
        await request_level()
        whitelist(allowed[1:])
        done(stamp.stat().st_mtime_ns//1000000)
        await asyncio.wait_for(community.role_worker,4)
        assert community.role_job['step']=='failed' and not cmd.exists()
        whitelist(allowed)
        stamp.unlink()
        community.role_job=None
        print('PASS one-click OP, offline builder, no duplicate, fresh backup, verified promotion/demotion, failed backup, whitelist change')
        # Restore controls are separate from the expensive dashboard reads.
        snapshot='mc-20261220T123456Z'
        report=dict(state='ready',updated=int(time.time()),records=[dict(snapshot=snapshot,at=100,started=80,size=500)],
                    completed=0,requested=0,restoreEnabled=True)
        community.write(community.RECOVERY,report)
        community.write(community.STATE/'keeper.json',dict(ready=True,pid=4321))
        async def restore(status,who=owner,headers=browser,**updates):
            body=dict(snapshot=snapshot,at=100,confirm='回档 '+snapshot)
            r=await client.post('/mc?hub=restore',json={**body,**updates},headers=headers,cookies=who)
            assert r.status==status,(r.status,await r.text())
            return r
        for cookie,status in [({},401),(normal,403),(session(1,39599),403),(owner,200)]:
            r=await client.get('/mc?hub=backups',cookies=cookie)
            assert r.status==status
            if status==200:assert (await r.json())['canRestore'] and 'no-store' in r.headers['Cache-Control']
            else:await restore(status,cookie)
        await restore(403,headers={**browser,'Origin':'https://example.org'})
        await restore(400,headers={'Origin':a.ORIGIN})
        await restore(400,snapshot='../world')
        await restore(400,confirm='')
        await restore(400,command='stop')
        await restore(409,at=99)
        community.write(community.RECOVERY,{**report,'state':'running'})
        await restore(409)
        community.write(community.RECOVERY,report)
        assert not (community.STATE/'restore.pending').exists()
        assert (await (await restore(200)).json())['restoring']
        await restore(409)
        assert (await client.post('/mc?hub=backup',json={},headers=browser,cookies=owner)).status==409
        assert (await client.post('/mc?hub=schedule',json={},headers=browser,cookies=owner)).status==409
        (community.STATE/'restore.pending').unlink()
        community.write(community.STATE/'restore.json',dict(step='done'))
        r=await client.post('/mc?hub=backup',json={},headers=browser,cookies=owner)
        assert (await r.json())['state']=='waiting'
        await restore(409)
        from unittest.mock import patch
        import relay_worker as worker
        assert worker.meter.history is history
        calls=[]
        def fake(provider,key):
            calls.append(provider)
            time.sleep(.075)
            if provider=='sakura':raise PermissionError()
            return ('manual' if provider=='openfrp' else 'already','1024B',key)
        async def poll(cookie,headers=browser,body=None):
            return await client.post('/mc?hub=traffic-sync',json={} if body is None else body,headers=headers,cookies=cookie)
        with patch.object(worker,'credential',lambda x:'test'),patch.object(worker,'query',fake):
            assert (await poll({})).status==401
            assert (await poll(normal)).status==403
            assert (await poll(session(1,39599))).status==403
            assert (await poll(owner,headers={**browser,'Origin':'https://example.org'})).status==403
            assert (await poll(owner,headers={'Origin':a.ORIGIN})).status==400
            assert (await poll(owner,body={'provider':'me'})).status==400
            assert (await client.get('/mc?hub=traffic-sync',cookies=owner)).status==404
            assert not calls
            first=asyncio.create_task(poll(owner))
            for _ in range(100):
                if calls:break
                await asyncio.sleep(.005)
            assert (await poll(owner)).status==409
            r=await first
            assert r.status==200
            result=await r.json()
            assert calls==list(worker.URLS)
            assert result['manualSync']['results']=={name:key!='sakura' for key,name in worker.meter.PLATFORMS.items()}
            assert result['pools']==(await (await client.get('/mc?hub=admin',cookies=owner)).json())['traffic']['pools']
            assert (await poll(owner)).status==429
            assert len(calls)==3
        print('PASS owner manual poll, cooldown, concurrency, partial failure and CSRF')
        print('PASS owner-only backups and restore, stale target, CSRF, duplicate and concurrent jobs')
        print('PASS auth, expiration, origin, whitelist, stale version, multiple players, receipt, stale pid, disable')

if __name__=='__main__':
    with tempfile.TemporaryDirectory() as folder:
        asyncio.run(run(Path(sys.argv[1]).resolve(),Path(folder)))
