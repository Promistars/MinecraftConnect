import asyncio
import base64
import hashlib
import io
import json
import os
import re
import secrets
import sqlite3
import struct
import sys
import time
import uuid
from contextlib import closing
from dataclasses import dataclass
from pathlib import Path

from aiohttp import web
sys.path.insert(0, str(Path(__file__).resolve().parent / 'image-lib'))
from PIL import Image
import p2p_probe
import signed_skins as signed

ROOT = Path(__file__).resolve().parent
HOME = ROOT.parent
STORE = HOME / 'wardrobe'
STORE.mkdir(mode=0o700, exist_ok=True)
ORIGIN = 'https://mc.example.com'
COOKIE = '__Secure-mc-closet'
LINK_COOKIE = '__Host-friendsmc-link'
LINK_TTL = 90
PAIR_TTL = 30 * 86400
SESSION_TTL = 43200
HEADERS = {'Cache-Control':'private, no-store', 'X-Content-Type-Options':'nosniff'}
tickets, sessions, images = {}, {}, {}
links, paired = {}, {}
locks = {}
jobs = {}
status_lock = asyncio.Lock()
status_cache = None
assets = {'viewer':'skinview3d.js','script':'closet.js','style':'closet.css'}


def reply(data):
    return web.json_response(data, headers=HEADERS)


def owner(digest):
    if not digest or not p2p_probe.active(digest):
        raise web.HTTPUnauthorized()
    with closing(sqlite3.connect((HOME/'invites.sqlite3').as_uri()+'?mode=ro',uri=True)) as db:
        row = db.execute('SELECT name FROM invites WHERE active=1 AND token=?',(digest,)).fetchone()
    if not row or not re.fullmatch('[A-Za-z0-9_]{3,16}',row[0]):
        raise web.HTTPUnauthorized()
    return row[0]


def issue(store, value, seconds):
    now = time.monotonic()
    for key, (_, expiry) in list(store.items()):
        if expiry <= now:
            del store[key]
    key = secrets.token_hex(32)
    store[key] = (value, now + seconds)
    return key


def lookup(store, key, consume=False):
    value, expiry = (store.pop if consume else store.get)(key,(None,0))
    if expiry <= time.monotonic():
        raise web.HTTPUnauthorized()
    return value


@dataclass
class PageLink:
    browser: str
    expires: float
    code: str
    device: str = ''
    state: str = 'waiting'


def device(request):
    match = re.fullmatch('Bearer ([0-9a-f]{64})',request.headers.get('Authorization',''))
    if not match:
        raise web.HTTPUnauthorized()
    digest = hashlib.sha256(match[1].encode()).hexdigest()
    owner(digest)
    return digest


def link_cookie(result, key, age):
    # A browser marker cannot mint a session without a fresh device approval.
    result.set_cookie(LINK_COOKIE,key,httponly=True,secure=True,samesite='Strict',
                      path='/',max_age=age)


def login(digest):
    result = reply(dict(name=owner(digest)))
    result.set_cookie(COOKIE,issue(sessions,digest,SESSION_TTL),secure=True,httponly=True,
                      samesite='Strict',path='/mc',max_age=SESSION_TTL)
    link_cookie(result,issue(paired,digest,PAIR_TTL),PAIR_TTL)
    return result


async def page_link(request, op):
    if request.method!='POST':
        raise web.HTTPMethodNotAllowed(request.method,['POST'])
    browser_call = op in ('begin','finish')
    if browser_call:
        if (request.headers.get('Origin')!=ORIGIN or request.headers.get('X-FriendsMC-Action')!='1'
                or request.headers.get('Sec-Fetch-Site','same-origin')!='same-origin'):
            raise web.HTTPForbidden()
    elif 'Origin' in request.headers or 'Sec-Fetch-Site' in request.headers:
        raise web.HTTPForbidden()
    if request.content_length not in (0,64) and not (
            op=='begin' and request.content_length is None and not request.can_read_body):
        raise web.HTTPBadRequest()
    raw = await request.read()
    now = time.monotonic()
    browser = request.cookies.get(LINK_COOKIE,'')
    if op=='begin':
        if raw:
            raise web.HTTPBadRequest()
        for key, item in list(links.items()):
            if item.expires<=now:
                del links[key]
        if len(links)>=512:
            raise web.HTTPTooManyRequests()
        # Only the short-lived challenge is passed to the Windows URL handler.
        # The verifier stays in the requesting tab's memory.
        secret = secrets.token_hex(32)
        challenge = hashlib.sha256(secret.encode()).hexdigest()
        code = f'{secrets.randbelow(1000000):06d}'
        result = reply(dict(challenge=challenge,secret=secret,code=code,ttl=LINK_TTL))
        if not re.fullmatch('[0-9a-f]{64}',browser):
            browser = secrets.token_hex(32)
        if paired.get(browser,(None,0))[1]<=now:
            link_cookie(result,browser,2*LINK_TTL)
        links[challenge] = PageLink(browser,now+LINK_TTL,code)
        return result

    if not re.fullmatch(b'[0-9a-f]{64}',raw):
        raise web.HTTPBadRequest()
    key = hashlib.sha256(raw).hexdigest() if op=='finish' else raw.decode('ascii')
    link = links.get(key)
    if not link or link.expires<=now:
        links.pop(key,None)
        raise web.HTTPGone()
    if op=='finish':
        if browser!=link.browser:
            raise web.HTTPForbidden()
        if link.state=='denied':
            del links[key]
            raise web.HTTPForbidden()
        if link.state!='approved':
            return web.Response(status=202,headers=HEADERS)
        del links[key]
        # Recheck whitelist and device revocation immediately before issuing cookies.
        return login(link.device)

    digest = device(request)
    if op=='approve' and link.state=='waiting':
        link.device = digest
        bound, until = paired.get(link.browser,(None,0))
        if bound!=digest or until<=now:
            link.state = 'checking'
            return web.Response(text=link.code,headers=HEADERS)
        link.state = 'approved'
    elif op in ('confirm','decline') and link.state=='checking' and link.device==digest:
        link.state = 'approved' if op=='confirm' else 'denied'
    else:
        raise web.HTTPConflict()
    return web.Response(status=204,headers=HEADERS)


def player_id(name):
    return uuid.UUID(bytes=hashlib.md5(('OfflinePlayer:'+name).encode()).digest(),version=3)


def worn(uid):
    try:
        skin = json.loads((HOME/'world/skinrestorer'/f'{uid}.json').read_bytes())
        if skin['provider']=='wardrobe' and skin['value']['signature']:
            return skin['argument'],None
        if skin['provider']=='web' and skin['value']['value'] and skin['value']['signature']:
            return skin['argument'],skin['variant']
    except (FileNotFoundError,ValueError,KeyError,TypeError):
        pass
    return None,None


def inventory(uid):
    folder = STORE/str(uid)
    folder.mkdir(mode=0o700,exist_ok=True)
    url, model = worn(uid)
    items = []
    for path in sorted(folder.glob('*.json'), key=lambda p:p.stat().st_mtime,reverse=True):
        data = json.loads(path.read_bytes())
        items.append(dict(id=path.stem,model=data['model'],name=data['name'],
                          active=bool(url and url==data.get('url') and model==data['model'])))
    for item in items:
        if url==signed.token(item['id']):
            item['active']=True
    for sid,(title,kind,path) in builtins.items():
        entry=next((i for i in items if i['id']==sid),None)
        if entry is None:
            entry=dict(id=sid,model=kind,active=url==signed.token(sid))
            items.append(entry)
        entry.update(name=title,builtin=True)
    return items


def face(name):
    uid = player_id(name)
    words = struct.unpack('>IIII',uid.bytes)
    index = words[0]^words[1]^words[2]^words[3]
    if index >= 2**31:
        index -= 2**32
    src = ROOT/'defaults'/f'{index%18}.png'
    for item in inventory(uid):
        if item['active']:
            src = picture(uid,item['id'])
            break
    with Image.open(src) if src.is_file() else fallback_skin() as image:
        skin = image.convert('RGBA')
    front = skin.crop((8,8,16,16))
    front.alpha_composite(skin.crop((40,8,48,16)))
    return 'data:image/png;base64,'+base64.b64encode(png(front)).decode()


def png(image):
    stream = io.BytesIO()
    image.save(stream,format='PNG')
    return stream.getvalue()


def fallback_skin():
    # Blank model for members without a skin. Never send this preview to MineSkin.
    return Image.new('RGBA',(64,64),(68,108,95,255))


builtins={}
for number,title,kind in [(15,'预设宽臂','classic'),(0,'预设细臂','slim')]:
    file=ROOT/'defaults'/f'{number}.png'
    if not file.is_file():
        continue
    with Image.open(file) as source:
        clean=source.convert('RGBA')
        clean.info.clear()
        key=hashlib.sha256(png(clean)+kind.encode()).hexdigest()
    builtins[key]=(title,kind,file)


def picture(uid,sid):
    if sid in builtins:
        return builtins[sid][2]
    return STORE/str(uid)/(sid+'.png')


def console(line):
    with os.fdopen(os.open(HOME/'paper-console.fifo',os.O_WRONLY|os.O_NONBLOCK),'wb') as fifo:
        fifo.write((line+'\n').encode('ascii'))


async def online():
    global status_cache
    async with status_lock:
        if status_cache and time.monotonic()-status_cache[0]<6:
            return status_cache[1]
        with (HOME/'fabric-console.log').open('rb') as log:
            log.seek(0,2)
            console('list')
            data = b''
            for _ in range(30):
                await asyncio.sleep(.1)
                data += log.read(65536)
                m = re.search(rb'System chat: There are (\d+) of a max of (\d+) players online: *([^\r\n]*)\r?\n',data)
                if m:
                    names = [n.strip() for n in m[3].decode().split(',') if n.strip()]
                    if len(names)==int(m[1]) and all(re.fullmatch('[A-Za-z0-9_]{3,16}',n) for n in names):
                        result = dict(limit=int(m[2]),players=[dict(name=n,face=face(n)) for n in names])
                        status_cache = (time.monotonic(), result)
                        return result
        raise web.HTTPServiceUnavailable()


def save_info(path, info):
    tmp = path.with_suffix('.tmp')
    tmp.write_text(json.dumps(info))
    tmp.replace(path)


async def wardrobe(request):
    global status_cache
    op = request.query['closet']
    if op in ('begin','finish','approve','confirm','decline'):
        return await page_link(request,op)
    if request.method in ('GET','HEAD'):
        if op in assets:
            return web.FileResponse(ROOT/assets[op],headers={'Cache-Control':'no-cache'})
        if op=='online':
            try:
                return reply(await online())
            except OSError:
                raise web.HTTPServiceUnavailable()
        if op=='texture':
            path = lookup(images,request.query.get('key'))
            return web.Response(body=path.read_bytes(),content_type='image/png',headers=HEADERS)
    elif op=='ticket':
        return web.Response(text=issue(tickets,device(request),90),headers=HEADERS)
    elif request.headers.get('Origin')!=ORIGIN:
        raise web.HTTPForbidden()
    elif op=='redeem':
        digest = lookup(tickets,await request.text(),True)
        return login(digest)
    digest = lookup(sessions,request.cookies.get(COOKIE))
    name = owner(digest)
    uid = player_id(name)
    folder = STORE/str(uid)
    items = inventory(uid)
    sid = request.query.get('id')
    item = next((x for x in items if x['id']==sid),None)
    if request.method in ('GET','HEAD'):
        if op=='list':
            return reply(dict(name=name,items=items,job=jobs.get(uid)))
        if op=='progress':
            return reply(jobs.get(uid,{}))
        if op=='image' and item:
            return web.Response(body=picture(uid,sid).read_bytes(),content_type='image/png',headers=HEADERS)
        raise web.HTTPNotFound()
    lock = locks.setdefault(uid,asyncio.Lock())
    if lock.locked() or jobs.get(uid,{}).get('running'):
        raise web.HTTPConflict(text='正在处理，请稍后再试')
    async with lock:
        if op=='upload':
            model = request.query.get('model')
            label = request.query.get('name','').strip()
            if model not in ('classic','slim') or not 1<=len(label)<=24:
                raise web.HTTPBadRequest(text='请检查皮肤名称和模型')
            data = await request.read()
            if len(data)>262144:
                raise web.HTTPBadRequest(text='文件超过 256 KB')
            try:
                with Image.open(io.BytesIO(data),formats=['PNG']) as image:
                    if image.size!=(64,64) or image.is_animated:
                        raise ValueError()
                    clean = image.convert('RGBA')
                    clean.info.clear()
                    raw = png(clean)
            except (OSError,ValueError,Image.DecompressionBombError,SyntaxError):
                raise web.HTTPBadRequest(text='请选择 64 × 64 的静态 PNG 皮肤')
            sid = hashlib.sha256(raw+model.encode()).hexdigest()
            if sid in builtins:
                return reply(dict(id=sid))
            if not (folder/(sid+'.json')).exists():
                if sum(not x.get('builtin') for x in items)>=24:
                    raise web.HTTPConflict(text='衣柜已满，请先移除一件皮肤')
                (folder/(sid+'.png')).write_bytes(raw)
                save_info(folder/(sid+'.json'),dict(name=label,model=model))
            return reply(dict(id=sid))
        if not item:
            raise web.HTTPNotFound()
        meta = folder/(sid+'.json')
        path = folder/(sid+'.png')
        if op=='delete':
            if sid in builtins:
                raise web.HTTPConflict(text='内置皮肤不能移除')
            if item['active']:
                raise web.HTTPConflict(text='请先换下正在穿的皮肤')
            meta.unlink()
            path.unlink()
            return reply(dict(ok=True))
        if op!='wear':
            raise web.HTTPNotFound()
        if item['active']:
            return reply(dict(ok=True))
        state=dict(id=sid,running=True,message='正在检查本地签名…',cached=False)
        jobs[uid]=state
        pending.add(task:=asyncio.create_task(apply_skin(uid,item,digest,state)))
        task.add_done_callback(pending.discard)
        return reply(state)


pending=set()


async def apply_skin(uid,item,digest,state):
    global status_cache
    sid=item['id']
    try:
        await signed.ensure(sid,picture(uid,sid),item['model'],state)
        if player_id(owner(digest))!=uid:
            raise RuntimeError('设备绑定已改变，请重新授权')
        state['message']='正在同步到游戏…'
        token=signed.token(sid)
        console(f'skin set wardrobe {token} {uid}')
        for _ in range(60):
            await asyncio.sleep(.25)
            if worn(uid)==(token,None):
                status_cache=None
                state.update(ok=True,message=('已复用本地签名' if state['cached'] else '签名已保存')+'，服务器已换肤。若画面未刷新，请重新进服。')
                return
        raise RuntimeError('游戏尚未确认，请刷新查看。签名已缓存。')
    except RuntimeError as exc:
        state.update(ok=False,message=str(exc))
    except Exception as exc:
        print('wardrobe error',type(exc).__name__,flush=True)
        state.update(ok=False,message='换肤失败，请检查授权或稍后再试。')
    finally:
        state['running']=False
