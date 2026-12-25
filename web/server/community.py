"""Private game dashboard. All data and writes share the device-bound wardrobe session."""
import asyncio, base64, gzip, hashlib, io, json, os, re, secrets, sqlite3, time
from contextlib import closing
from datetime import datetime, timezone
from pathlib import Path
from aiohttp import web
import closet as auth
import route_history
from PIL import Image, ImageOps

WEB=Path(__file__).resolve().parent
HOME=WEB.parent
STATE=HOME/'friendsmc-state'
ATLAS=STATE/'atlas'
DATA=HOME/'community'
RECOVERY=Path('/run/friendsmc-recovery.json')
OWNER='ExampleOwner'
ADMIN_TTL=3600
HEADERS=dict(auth.HEADERS)
TRACKS=('线路一','线路二','线路三')
admin_lock=asyncio.Lock()
cached=(0,None,None)
first_seen={}
last_action={}


def read(path,default=None):
    try:return json.loads(path.read_bytes())
    except (OSError,ValueError):return {} if default is None else default


def write(path,value):
    tmp=path.with_name('.'+secrets.token_hex(12))
    try:
        with tmp.open('xb') as f:f.write(value if isinstance(value,bytes) else json.dumps(value).encode())
        os.replace(tmp,path)
    finally:tmp.unlink(missing_ok=True)


def require(cond,text='请核对输入内容'):
    if not cond:raise web.HTTPBadRequest(text=text)


def text(value,limit):
    require(isinstance(value,str) and 1<=len(value.strip())<=limit)
    require(not any(ord(c)<32 for c in value))
    return value.strip()


def identity(request,privileged=False):
    key=request.cookies.get(auth.COOKIE)
    digest=auth.lookup(auth.sessions,key)
    who=auth.owner(digest)
    if privileged:
        if who!=OWNER:raise web.HTTPForbidden()
        if auth.sessions[key][1]-time.monotonic()<=auth.SESSION_TTL-ADMIN_TTL:
            raise web.HTTPForbidden(text='管理授权已过期，请在联机工具里按 K 重新授权。')
    return who


def group():
    with closing(sqlite3.connect((HOME/'invites.sqlite3').as_uri()+'?mode=ro',uri=True)) as db:
        return [n for n, in db.execute('SELECT name FROM invites WHERE active=1 ORDER BY name')
                if n and re.fullmatch(r'[A-Za-z0-9_]{3,16}',n)]


def entries(file):
    return {p['name']:p for p in read(HOME/file,[]) if p.get('uuid')==str(auth.player_id(p['name']))}


def history():
    # Scan only game join events, never store chat, IPs or login tokens.
    paths=sorted((HOME/'logs').glob('????-??-??-*.log.gz'))
    for f in paths+[HOME/'logs/latest.log']:
        if f.name in first_seen:continue
        found={}
        try:
            day=f.name[:10] if f.suffix=='.gz' else datetime.fromtimestamp(f.stat().st_mtime,timezone.utc).date().isoformat()
            with (gzip.open if f.suffix=='.gz' else open)(f,'rt',errors='replace') as log:
                for line in log:
                    m=re.match(r'^\[(\d\d:\d\d:\d\d)\] \[Server thread/INFO\]: (?:System chat: )?([a-zA-Z0-9_]{3,16}) joined the game\s*$',line)
                    if m and m[2] not in found:found[m[2]]=day+'T'+m[1]+'Z'
        except (OSError,EOFError,ValueError):continue
        first_seen[f.name]=found
    merged={}
    for f in paths+[HOME/'logs/latest.log']:
        for who,at in first_seen.get(f.name,{}).items():
            if who not in merged or at<merged[who]:merged[who]=at
    first_seen.pop('latest.log',None)
    return merged


def player_stats():
    global cached
    members=set(group()) & entries('whitelist.json').keys()
    if cached[0]>time.monotonic() and cached[2]==members:return cached[1]
    db=HOME/'world/players'
    joins=history()
    items=[]
    for name in sorted(members):
        uid=auth.player_id(name)
        stats=read(db/'stats'/f'{uid}.json').get('stats',{})
        custom=stats.get('minecraft:custom',{})
        advancements=read(db/'advancements'/f'{uid}.json')
        done=sorted(k.split(':',1)[1] for k,v in advancements.items()
                    if k.startswith('minecraft:') and not k.startswith('minecraft:recipes/') and isinstance(v,dict) and v.get('done'))
        dist=sum(v for k,v in custom.items() if k.endswith('_one_cm'))
        skin,_=auth.worn(uid)
        try:face=auth.face(name)
        except (OSError,ValueError):face=''
        items.append(dict(name=name,face=face,first=joins.get(name),play=custom.get('minecraft:play_time',0)//20,
                          deaths=custom.get('minecraft:deaths',0),distance=dist//100,
                          mined=sum(stats.get('minecraft:mined',{}).values()),
                          kills=custom.get('minecraft:mob_kills',0),achievements=done,
                          avatar=hashlib.sha256((skin or '').encode()).hexdigest()[:10]))
    cached=(time.monotonic()+45,items,members)
    return items


def skin(name):
    uid=auth.player_id(name)
    for item in auth.inventory(uid):
        if item['active']:return auth.picture(uid,item['id']).read_bytes()
    words=auth.struct.unpack('>IIII',uid.bytes)
    n=words[0]^words[1]^words[2]^words[3]
    if n>=2**31:n-=2**32
    return (WEB/'defaults'/f'{n%18}.png').read_bytes()


def readings():
    guard=read(STATE/'keeper.json')
    pulse=read(STATE/'pulse.json')
    now=int(time.time())
    fresh=now-guard.get('at',0)<22 and guard.get('ready') and now-pulse.get('at',0)<22
    online=pulse.pop('players',{}) if fresh else {}
    series=[]
    try:
        with closing(sqlite3.connect((STATE/'metrics.db').as_uri()+'?mode=ro',uri=True,timeout=.3)) as db:
            for body, in db.execute('SELECT body FROM samples ORDER BY at DESC LIMIT 120'):
                m=json.loads(body)
                series.append([m['at'],None if m.get('paused') else m.get('tps'),m.get('mspt'),m.get('heap'),m.get('gcMs'),
                               m.get('chunkPeak'),*[m['routes'].get(n) for n in TRACKS]])
    except (OSError,sqlite3.Error):pass
    return dict(ready=bool(fresh),pulse=pulse if fresh else {},routes=guard.get('routes',{}) if now-guard.get('at',0)<22 else {},
                graph=series[::-1],positions=online)


def store():
    DATA.mkdir(mode=0o700,exist_ok=True)
    return read(DATA/'board.json',{'pins':[],'photos':[],'notices':[],'share':[]})


def player_limit():
    try:
        for line in (HOME/'server.properties').read_text(encoding='utf-8').splitlines():
            if line.startswith('max-players='):return int(line.split('=',1)[1])
    except (OSError,ValueError):pass
    return None


def public_state():
    board=store()
    data=readings()
    pos=data.pop('positions')
    people=player_stats()
    def location(p):
        position=pos.get(str(auth.player_id(p['name'])))
        if position and position.get('dimension')=='minecraft:overworld' and p['name'] in board['share']:
            return position
    data['players']=[dict(p,online=str(auth.player_id(p['name'])) in pos,position=location(p)) for p in people]
    data.update(board=board,atlas=read(ATLAS/'index.json'),limit=player_limit())
    return data


async def online(request):
    # Older pages used this URL directly. Apply the same session and membership
    # checks as the handbook, never forwarding raw pulse data or positions.
    if request.headers.get('Sec-Fetch-Site')=='cross-site':raise web.HTTPForbidden()
    identity(request)
    data=await asyncio.to_thread(public_state)
    identity(request)
    if not data['ready']:raise web.HTTPServiceUnavailable()
    return auth.reply(dict(limit=data['limit'],players=[
        dict(name=p['name'],face=p['face']) for p in data['players'] if p['online']]))


def picture_response(path,kind):
    if not path.is_file() or path.is_symlink():raise web.HTTPNotFound()
    return web.FileResponse(path,headers={**HEADERS,'Content-Type':kind})


def add_photo(raw):
    try:
        with Image.open(io.BytesIO(raw),formats=['PNG','JPEG','WEBP']) as img:
            require(img.width*img.height<=18000000 and not getattr(img,'is_animated',False))
            image=ImageOps.exif_transpose(img).convert('RGB')
            image.thumbnail((1920,1200))
            out=io.BytesIO()
            image.save(out,format='JPEG',quality=85,optimize=True)
            return out.getvalue()
    except (ValueError,OSError,SyntaxError,Image.DecompressionBombError):
        raise web.HTTPBadRequest(text='图片格式或尺寸不合适')


def console_summary():
    lines=[]
    with (HOME/'fabric-console.log').open('rb') as f:
        f.seek(max(f.seek(0,2)-196608,0))
        for line in f.read().decode(errors='replace').splitlines():
            m=re.match(r'^\[(\d\d:\d\d:\d\d)\] \[([^]]+)/(WARN|ERROR|INFO)\]: (.*)',line)
            if not m:continue
            content=m[4]
            if m[3]!='INFO':
                if any(t in content.lower() for t in ['token','session','auth','http','signature','secret','skin','profile','cookie','uuid','key=']):continue
                content=re.sub(r'([a-zA-Z0-9_\-]{26,}|[0-9a-fA-F:.]{8,})','…',content)
            elif not re.match(r"(Done \(|Stopping server|Server empty |Saving worlds|Starting minecraft server version|Can't keep up|System chat: (Saved the game|\[Chunky\]|[A-Za-z0-9_]+ (joined|left) the game))",content):continue
            lines.append(m[1]+' '+m[3]+' '+content[:165])
    return lines[-45:]


def construction_choice():
    return read(STATE/'construction.json',dict(revision='',players=[]))


def construction_status(people,guard):
    config=construction_choice()
    report=read(STATE/'construction-status.json')
    pulse=read(STATE/'pulse.json')
    online=pulse.get('players',{}) if guard.get('ready') and 0<=time.time()-pulse.get('at',0)<18 else None
    fresh=bool(guard.get('pid') and report.get('pid')==guard['pid']
               and 0<=time.time()-report.get('at',0)<15)
    synced=fresh and report.get('revision')==config['revision']
    selected=set(config['players'])
    rows=[]
    for p in people:
        name=p['name']
        uid=str(auth.player_id(name))
        if not p['allowed'] and uid not in selected:continue
        info=report.get('players',{}).get(uid) if synced else None
        rows.append(dict(name=name,enabled=uid in selected,live=info,
                         online=True if info else (uid in online if online is not None else None)))
    return dict(revision=config['revision'],fresh=fresh,synced=synced,players=rows,at=report.get('at',0))


def set_construction(name,enabled,revision=None):
    require(isinstance(name,str) and re.fullmatch('[A-Za-z0-9_]{3,16}',name) and type(enabled) is bool)
    current=construction_choice()
    if revision is not None and revision!=current['revision']:
        raise web.HTTPConflict(text='名单已变动，请刷新后操作。')
    ids=set(current['players'])
    uid=str(auth.player_id(name))
    if enabled:
        require(name in group() and name in entries('whitelist.json'),'只能为已绑定的白名单玩家开启。')
        ids.add(uid)
    else:
        ids.discard(uid)
    if ids!=set(current['players']):
        write(STATE/'construction.json',dict(revision=secrets.token_hex(8),players=sorted(ids)))


def backup_view():
    report=read(RECOVERY)
    job=read(STATE/'restore.json')
    now=int(time.time())
    active=bool(job) and job.get('step') not in ('done','failed','reverted')
    if job.get('step')=='queued' and now-job['created']>120:
        job=dict(job,step='expired')
        active=False
    fresh=0<=now-report.get('updated',0)<45
    pending=STATE/'backup.request'
    stamp=pending.stat().st_mtime_ns//1000000 if pending.is_file() else 0
    if stamp>report.get('requested',0) and report.get('state')!='running':
        report.update(requested=stamp,state='waiting')
    guard=read(STATE/'keeper.json')
    report.update(checked=now,restore=job,restoring=active,fresh=fresh,
                  canRestore=bool(not role_busy() and fresh and report.get('restoreEnabled') and not active
                      and report.get('state') in ('ready','deferred') and guard.get('ready')
                      and guard.get('pid') and not any((STATE/n).exists() for n in
                      ('maintenance.json','maintenance.cancel','manual-stop','roles.pending'))))
    return report


def queue_restore(body):
    require(set(body)=={'snapshot','confirm','at'} and type(body['at']) is int)
    tag=body['snapshot']
    require(isinstance(tag,str) and re.fullmatch('mc-[0-9]{8}T[0-9]{6}Z',tag)
            and body['confirm']=='回档 '+tag,'请核对回档确认内容。')
    report=backup_view()
    if not report['canRestore']:raise web.HTTPConflict(text='服务忙或备份状态过期，请刷新后核对。')
    record=next((p for p in report['records'] if p['snapshot']==tag and p['at']==body['at']),None)
    if record is None:raise web.HTTPConflict(text='备份列表已变化，请重新选择。')
    guard=read(STATE/'keeper.json')
    now=int(time.time())
    job=dict(id=secrets.token_hex(12),step='queued',created=now,updated=now,
             snapshot=tag,pid=guard['pid'],size=record['size'],started=record['started'])
    write(STATE/'restore.json',job)
    write(STATE/'restore.pending',b'1')
    return backup_view()


def player_panel():
    allow=entries('whitelist.json')
    ops=entries('ops.json')
    with closing(sqlite3.connect((HOME/'invites.sqlite3').as_uri()+'?mode=ro',uri=True)) as db:
        people=[dict(name=n,allowed=n in allow,level=ops.get(n,{}).get('level',0),
                     device=hashlib.sha256(t.encode()).hexdigest()[:10] if t else '')
                for n,t in db.execute('SELECT name,token FROM invites WHERE active=1 ORDER BY name')]
    guard=read(STATE/'keeper.json')
    return dict(people=people,construction=construction_status(people,guard),roleJob=role_job)

def administration():
    guard=read(STATE/'keeper.json')
    with closing(sqlite3.connect((HOME/'invites.sqlite3').as_uri()+'?mode=ro',uri=True)) as db:
        codes=[r[0][:16] for r in db.execute('SELECT code FROM invites WHERE name IS NULL AND active=0 ORDER BY rowid DESC')]
    return dict(**player_panel(),codes=codes,backups=backup_view(),console=console_summary(),
                routePlayers=route_history.recent_players(),traffic=traffic_view(),
                maintenance=(STATE/'maintenance.json').exists(),events=guard.get('events',[]),starts=guard.get('starts',[]))


def player_routes(body):
    player=text(body.get('player'),16)
    require(re.fullmatch('[A-Za-z0-9_]{3,16}',player))
    now=int(time.time()*1000)
    oldest=now-route_history.RETENTION
    period=body.get('period')
    if period=='custom':
        begin,end=body.get('begin'),body.get('end')
        require(type(begin) is int and type(end) is int and begin < end,'请选择有效的起止时间。')
        require(end-begin<=86400000,'单次查询最多 24 小时。')
        require(oldest<=end and begin<=now,'请选择最近 7 天内的时段。')
        begin,end=max(begin,oldest),min(end,now)
    elif period=='latest':
        end=route_history.recent_players().get(player,now)
        begin=max(oldest,end-300000)
    else:
        require(type(period) is int and period in (15,60,360,1440))
        begin,end=now-period*60000,now
    return route_history.chart_data(player,begin,end)


def request_backup():
    path=STATE/'backup.request'
    path.touch()
    return path.stat().st_mtime_ns//1000000


def say(words):
    # One fixed literal command; reject selectors, line breaks and control characters.
    require('@' not in words and words.isprintable(),'公告不能包含 @ 或控制字符')
    with os.fdopen(os.open(HOME/'paper-console.fifo',os.O_NONBLOCK|os.O_WRONLY),'wb') as f:
        f.write(('say [FriendsMC] '+words+'\n').encode())


# A confirmed OP change belongs to the server. Closing the tab must not cancel it.
role_worker=None
role_job=None

def role_busy():
    return bool(role_job and role_job['step'] in ('backup','applying'))

def role_progress(name,level,step,message):
    global role_job
    role_job=dict(name=name,level=level,step=step,message=message,at=int(time.time()))

def operator_target(name):
    require(isinstance(name,str) and re.fullmatch('[A-Za-z0-9_]{3,16}',name) and name!=OWNER)
    with closing(sqlite3.connect((HOME/'invites.sqlite3').as_uri()+'?mode=ro',uri=True)) as db:
        record=db.execute('SELECT token FROM invites WHERE active=1 AND name=?',(name,)).fetchone()
    require(record and record[0] and name in entries('whitelist.json'),'只能调整已绑定的白名单成员。')
    return record[0],entries('ops.json').get(name,{}).get('level',0)

def role_guard():
    guard=read(STATE/'keeper.json')
    if (not guard.get('ready') or not guard.get('pid') or not 0<=time.time()-guard.get('at',0)<22
        or any((STATE/n).exists() for n in ('maintenance.json','manual-stop','roles.pending','restore.pending'))
        or backup_view()['restoring']):
        raise web.HTTPConflict(text='服务正在维护或状态过期，未下发权限变更。')
    return guard['pid']

def recent_backup(report):
    return bool(report.get('records') and 0<=time.time()-report['records'][0]['at']<=300)

def queue_operator(body,digest):
    global role_worker
    name=body.get('name')
    change=body.get('change')
    require(change in ('level0','level1','level2','level3'))
    level=int(change[-1])
    before=operator_target(name)
    if role_busy():
        if role_job['name']==name and role_job['level']==level:return role_job
        raise web.HTTPConflict(text='有权限任务正在执行，请等它完成。')
    if 'before' in body and body['before']!=before[1]:
        raise web.HTTPConflict(text='当前权限已经变化，请核对后重试。')
    if before[1]==level:
        role_progress(name,level,'done','当前已经是所选权限，无需修改。')
        return role_job
    pid=role_guard()
    report=backup_view()
    if not report['fresh']:raise web.HTTPConflict(text='备份服务状态过期，未提交权限变更。')
    if report.get('state') in ('running','waiting'):
        stamp=report.get('requested',0)
        previous=report['records'][0]['snapshot'] if report.get('records') else None
    elif report.get('state') in ('ready','deferred') and recent_backup(report):
        stamp=previous=None
    else:
        previous=report['records'][0]['snapshot'] if report.get('records') else None
        stamp=request_backup()
    if stamp is not None:
        role_progress(name,level,'backup','等待备份完成，随后自动应用。可以关闭页面。')
    else:
        role_progress(name,level,'applying','已核对最近 5 分钟的备份，正在应用。')
    role_worker=asyncio.create_task(finish_operator(name,change,digest,before,pid,stamp,previous))
    return role_job

async def finish_operator(name,change,digest,before,pid,stamp,previous):
    level=int(change[-1])
    try:
        until=time.monotonic()+900
        if stamp is not None:
            while True:
                data=backup_view()
                if time.monotonic()>=until:
                    raise web.HTTPConflict(text='备份等待超时，权限未修改。')
                if data.get('state')=='failed' and data.get('requested',0)>=stamp:
                    raise web.HTTPConflict(text='备份失败，权限未修改。请检查备份状态。')
                if (data['fresh'] and data.get('completed',0)>=stamp and recent_backup(data)
                        and data['records'][0]['snapshot']!=previous):
                    break
                await asyncio.sleep(1)
        async with admin_lock:
            if role_guard()!=pid or auth.owner(digest)!=OWNER or operator_target(name)!=before:
                raise web.HTTPConflict(text='游戏进程、设备绑定或原权限发生变化，已取消。')
            if not recent_backup(backup_view()):
                raise web.HTTPConflict(text='近期备份校验失败，权限未修改。')
            role_progress(name,level,'applying','备份已确认，正在等待游戏服回执。')
            await send_role(name,change)
            role_progress(name,level,'done','游戏服已确认，权限已刷新。')
    except web.HTTPConflict as e:
        role_progress(name,level,'failed',e.text)
    except (web.HTTPBadRequest,web.HTTPUnauthorized,web.HTTPForbidden):
        role_progress(name,level,'failed','设备授权或白名单已变化，已取消。')
    except Exception as exc:
        print('Operator update failed',type(exc).__name__,flush=True)
        role_progress(name,level,'failed','未确认权限变更，请检查当前等级。')


async def role(name,change):
    require(name!=OWNER and name in group() and change in ('allow','deny'))
    if change=='deny' and name in entries('ops.json'):raise web.HTTPConflict(text='请先撤销这名玩家的 OP。')
    state=read(RECOVERY)
    if not state.get('records') or time.time()-state['records'][0]['at']>300:
        request_backup()
        raise web.HTTPConflict(text='已安排权限变更前的备份。等「最近备份」更新后再确认。')
    await send_role(name,change)


async def send_role(name,change):
    msg=STATE/'roles.pending'
    key=secrets.token_hex(8)
    if msg.exists() or not readings()['ready']:raise web.HTTPConflict(text='游戏服正在忙，请稍后重试。')
    write(msg,(key+' '+name+' '+change).encode())
    for _ in range(44):
        await asyncio.sleep(.25)
        result=STATE/'roles.result'
        if result.exists() and result.read_text().strip()==key+' ok':
            if change in ('allow','deny'):ok=(name in entries('whitelist.json'))==(change=='allow')
            else:ok=entries('ops.json').get(name,{}).get('level',0)==int(change[-1])
            if not ok:break
            if change=='deny':set_construction(name,False);auth.console('kick '+name+' Whitelist updated')
            return
    if msg.exists() and msg.read_text().startswith(key+' '):msg.unlink(missing_ok=True)
    raise web.HTTPConflict(text='未确认变更成功，请刷新核对。')


async def admin(op,body,digest=None):
    if role_busy() and (op in ('schedule','restore') or (op=='role' and body.get('change') in ('allow','deny'))):
        raise web.HTTPConflict(text='请等权限变更完成后再操作。')
    if op in ('backup','restore','schedule','role') and backup_view()['restoring']:
        raise web.HTTPConflict(text='回档正在进行，请等待本次任务结束。')
    if op=='restore':
        return queue_restore(body)
    if op in ('issue','revoke'):
        with closing(sqlite3.connect(HOME/'invites.sqlite3',timeout=1)) as db,db:
            if op=='issue':
                value=secrets.token_urlsafe(18)
                db.execute('INSERT INTO invites(code) VALUES (?)',(hashlib.sha256(value.encode()).hexdigest(),))
                return dict(code=value,key=hashlib.sha256(value.encode()).hexdigest()[:16])
            key=body.get('key','')
            require(re.fullmatch('[a-f0-9]{16}',key))
            rows=db.execute('DELETE FROM invites WHERE substr(code,1,16)=? AND name IS NULL AND active=0',(key,))
            require(rows.rowcount==1,'邀请码已使用或已撤销')
    elif op=='construction':
        require(set(body)=={'name','enabled','revision'} and isinstance(body['revision'],str))
        await asyncio.to_thread(set_construction,body['name'],body['enabled'],body['revision'])
        return await asyncio.to_thread(administration)
    elif op=='role':
        if body.get('change') not in ('allow','deny'):
            require(digest and auth.owner(digest)==OWNER)
            return dict(roleJob=queue_operator(body,digest))
        await role(text(body.get('name'),16),body.get('change'))
    elif op=='backup':
        require(time.time()-last_action.get('backup',0)>30,'备份已提交，请稍候。')
        if backup_view().get('state') in ('running','waiting'):
            raise web.HTTPConflict(text='已有备份任务，请勿重复提交。')
        request_backup();last_action['backup']=time.time()
        return backup_view()
    elif op=='schedule':
        (STATE/'maintenance.cancel').unlink(missing_ok=True)
        write(STATE/'maintenance.json',dict(at=int(time.time())))
    elif op=='cancel':
        (STATE/'maintenance.cancel').touch()
        (STATE/'maintenance.json').unlink(missing_ok=True)
    elif op=='notice':
        words=text(body.get('text'),140)
        say(words)
        board=store()
        board['notices']=[dict(id=secrets.token_hex(8),text=words,at=int(time.time()),by=OWNER)]+board['notices'][:29]
        write(DATA/'board.json',board)
    else:raise web.HTTPNotFound()
    return dict(ok=True)


# Manual reads use the very same provider whitelist, credentials and file lock as the timer.
# The browser cannot provide endpoints or authorization, or start a check-in.
manual_poll=None
manual_status={}
POLL_COOLDOWN=60


def traffic_view():
    data=route_history.traffic()
    data['manualSync']=manual_status.copy()
    return data


def poll_balances():
    import relay_worker as worker
    results={}
    with worker.lock():
        for provider in worker.URLS:
            pool=worker.meter.PLATFORMS[provider]
            try:
                results[pool]=bool(worker.refresh(provider))
            except Exception:
                results[pool]=False
    return results


async def finish_poll(started):
    global manual_status
    try:
        results=await asyncio.to_thread(poll_balances)
    except Exception:
        results={}
    manual_status=dict(started=started,finished=int(time.time()),results=results,
                       retryAt=started+POLL_COOLDOWN)


async def synchronize(request,body):
    global manual_poll,manual_status
    require(body=={})
    identity(request,True)
    now=int(time.time())
    # No await between checking the previous task and registering this one.
    if manual_poll is not None and not manual_poll.done():
        raise web.HTTPConflict(text='正在查询平台余额，请稍候。')
    wait=manual_status.get('retryAt',0)-now
    if wait>0:
        raise web.HTTPTooManyRequests(headers={'Retry-After':str(wait)},text=f'请在 {wait} 秒后再同步。')
    manual_status=dict(started=now,retryAt=now+POLL_COOLDOWN)
    manual_poll=asyncio.create_task(finish_poll(now))
    await asyncio.shield(manual_poll)
    data=await asyncio.to_thread(traffic_view)
    identity(request,True)
    return auth.reply(data)


async def handle(request):
    op=request.query['hub']
    get=request.method in ('GET','HEAD')
    if get and op in ('css','js'):
        return web.FileResponse(WEB/('community.'+op),headers={'Cache-Control':'no-cache','X-Content-Type-Options':'nosniff'})
    if not get and request.headers.get('Origin')!=auth.ORIGIN:raise web.HTTPForbidden()
    if request.headers.get('Sec-Fetch-Site')=='cross-site':raise web.HTTPForbidden()
    if op.startswith('addon-'):
        import addon_store
        if op in addon_store.DEVICE:
            return await addon_store.serve(request,op,None,None)
        if op not in addon_store.ADMIN:raise web.HTTPNotFound()
        def check_owner():return identity(request,True)
        check_owner()
        if get:
            if op!='addon-list':raise web.HTTPNotFound()
            return await addon_store.serve(request,op,None,check_owner)
        require(request.method=='POST' and request.headers.get('X-FriendsMC-Action')=='1' and op!='addon-list')
        body=None
        if op!='addon-upload':
            raw=await request.read()
            require(len(raw)<4096)
            try:body=json.loads(raw)
            except (ValueError,UnicodeError):raise web.HTTPBadRequest()
            require(isinstance(body,dict))
        return await addon_store.serve(request,op,body,check_owner)
    who=identity(request,op in ('admin','player-settings','backups','traffic','traffic-sync','routes','issue','revoke','role','construction','backup','restore','schedule','cancel','notice'))
    if get:
        if op=='state':
            state=await asyncio.to_thread(public_state)
            return auth.reply(dict(state,me=who,admin=who==OWNER))
        if op=='backups':
            report=await asyncio.to_thread(backup_view)
            identity(request,True)
            return auth.reply(report)
        if op in ('admin','player-settings'):
            result=await asyncio.to_thread(administration if op=='admin' else player_panel)
            identity(request,True)
            return auth.reply(result)
        if op=='skin':
            who=request.query.get('who')
            require(who in entries('whitelist.json'))
            return web.Response(body=skin(who),content_type='image/png',headers=HEADERS)
        if op=='tile':
            x,z=request.query.get('x',''),request.query.get('z','')
            require(all(re.fullmatch(r'-?\d{1,6}',v) for v in (x,z)))
            return picture_response(ATLAS/f'r.{x}.{z}.png','image/png')
        if op=='photo':
            key=request.query.get('id','')
            require(re.fullmatch('[a-f0-9]{16}',key))
            return picture_response(DATA/(key+'.jpg'),'image/jpeg')
        raise web.HTTPNotFound()
    require(request.headers.get('X-FriendsMC-Action')=='1')
    if op=='upload':
        title=text(request.query.get('title'),40)
        require(time.time()-last_action.get('photo:'+who,0)>8,'请稍等几秒再上传')
        raw=await request.read()
        require(0<len(raw)<1024*1024)
        last_action['photo:'+who]=time.time()
        pic=await asyncio.to_thread(add_photo,raw)
    else:
        raw=await request.read()
        require(len(raw)<4096)
        try:body=json.loads(raw)
        except (ValueError,UnicodeError):raise web.HTTPBadRequest()
        require(isinstance(body,dict))
    if op=='traffic-sync':return await synchronize(request,body)
    if op=='traffic':
        async with admin_lock:
            identity(request,True)
            try:await asyncio.to_thread(route_history.set_meter,body)
            except ValueError:raise web.HTTPBadRequest(text='请核对平台和余额。')
            return auth.reply(await asyncio.to_thread(traffic_view))
    if op=='routes':
        result=await asyncio.to_thread(player_routes,body)
        identity(request,True)
        return auth.reply(result)
    if op in ('issue','revoke','role','construction','backup','restore','schedule','cancel','notice'):
        async with admin_lock:
            identity(request,True)
            return auth.reply(await admin(op,body,auth.lookup(auth.sessions,request.cookies.get(auth.COOKIE))))
    identity(request)
    board=store()
    record=dict(at=int(time.time()),id=secrets.token_hex(8),by=who)
    if op=='upload':
        require(len(board['photos'])<120 and sum(x['by']==who for x in board['photos'])<30,'相册已满，请先移除旧照片。')
        write(DATA/(record['id']+'.jpg'),pic)
        board['photos'].insert(0,dict(record,title=title))
    elif op=='pin':
        coords=[body.get(n) for n in ('x','y','z')]
        require(all(type(a)==int and abs(a)<=29999984 for a in coords) and -64<=coords[1]<=319)
        require(len(board['pins'])<160 and sum(x['by']==who for x in board['pins'])<30,'坐标收藏已满')
        require(body.get('world') in ('overworld','the_nether','the_end'))
        board['pins'].insert(0,dict(record,title=text(body.get('title'),26),world=body['world'],x=coords[0],y=coords[1],z=coords[2]))
    elif op=='share':
        board['share']=[n for n in board['share'] if n!=who]
        if body.get('on') is True:board['share'].append(who)
    elif op=='remove':
        category=body.get('category')
        require(category in ('pins','photos','notices'))
        row=next((x for x in board[category] if x['id']==body.get('id')),None)
        if not row:raise web.HTTPNotFound()
        if row['by']!=who or category=='notices':identity(request,True)
        board[category].remove(row)
        if category=='photos' and re.fullmatch('[a-f0-9]{16}',row['id']):
            (DATA/(row['id']+'.jpg')).unlink(missing_ok=True)
    else:raise web.HTTPNotFound()
    write(DATA/'board.json',board)
    return auth.reply(dict(ok=True))
