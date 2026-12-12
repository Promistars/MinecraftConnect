import asyncio
import base64
import json
import hashlib
import re
import time
import aiohttp
from aiohttp import web
from pathlib import Path

root = Path(__file__).resolve().parent.parent/'wardrobe'/'signed'
root.mkdir(mode=0o700, parents=True, exist_ok=True)
gate = asyncio.Lock()
base = 'https://api.mineskin.org/v2/'
retry_at = 0


def token(sid):
    return sid[:16]


def load(key):
    file = root/(key+'.json')
    return json.loads(file.read_bytes()) if file.exists() else None


def store(sid, prop, model):
    data = json.loads(base64.b64decode(prop['value'],validate=True))['textures']['SKIN']
    if not re.fullmatch(r'https?://textures\.minecraft\.net/texture/[a-f0-9]{50,64}', data['url']):
        raise ValueError('texture domain')
    if data.get('metadata',{}).get('model','classic') != model or not base64.b64decode(prop['signature'],validate=True):
        raise ValueError('model or signature')
    key = token(sid)
    existing = load(key)
    if existing and existing['sid'] != sid:
        raise ValueError('cache collision')
    tmp = root/(key+'.tmp')
    tmp.write_text(json.dumps(dict(sid=sid,property=dict(name='textures',value=prop['value'],signature=prop['signature']))))
    tmp.replace(root/(key+'.json'))


async def profile(request):
    key = request.match_info['key']
    entry = load(key[:16])
    if not entry or key not in (token(entry['sid']),entry['sid'][:32]):
        raise web.HTTPNotFound()
    return web.json_response(dict(id=entry['sid'][:32],name=key[:16],properties=[entry['property']]),
                             headers={'Cache-Control':'no-store'})


class Rejected(Exception):
    pass


async def request(client, endpoint, data=None):
    global retry_at
    await asyncio.sleep(max(0,retry_at-time.monotonic()))
    async with client.request('GET' if data is None else 'POST',base+endpoint,data=data,allow_redirects=False) as r:
        if r.status==429:
            delay=r.headers.get('Retry-After','30')
            retry_at=time.monotonic()+max(10,int(delay) if delay.isdecimal() else 30)
        if 400<=r.status<500 and r.status not in (408,429):
            raise Rejected()
        r.raise_for_status()
        result=await r.json()
        if not isinstance(result,dict):
            raise ValueError()
        return result


async def ensure(sid,path,model,state):
    async with gate:
        saved=load(token(sid))
        if saved and saved['sid']==sid:
            state['cached']=True
            return
        job=None
        async with aiohttp.ClientSession(headers={'User-Agent':'FriendsMC-Closet/1.0'},
                                    timeout=aiohttp.ClientTimeout(total=75)) as client:
            for attempt in range(3):
                state['message']=['正在申请签名…','签名服务暂时无响应，正在第 1 次重试…','正在第 2 次重试…'][attempt]
                try:
                    if attempt:
                        await asyncio.sleep(attempt*8)
                    if not job:
                        form=aiohttp.FormData()
                        form.add_field('file',path.read_bytes(),filename='skin.png',content_type='image/png')
                        form.add_field('variant',model)
                        form.add_field('visibility','unlisted')
                        response=await request(client,'queue',form)
                        job=response['job']['id']
                        if not re.fullmatch('[0-9a-f]{24}',job):
                            job=None
                            raise ValueError()
                    for _ in range(12):
                        await asyncio.sleep(3)
                        response=await request(client,'queue/'+job)
                        if 'skin' in response:
                            store(sid,response['skin']['texture']['data'],model)
                            return
                        if response['job']['status']=='failed':
                            job=None
                            raise ValueError()
                    raise TimeoutError()
                except Rejected:
                    raise RuntimeError('签名服务未接受这张图片，请检查文件或稍后再试。')
                except (aiohttp.ClientError,asyncio.TimeoutError,TimeoutError,ValueError,KeyError,TypeError) as exc:
                    print('Skin signing',attempt+1,type(exc).__name__,getattr(exc,'status',''),flush=True)
        raise RuntimeError('签名服务暂时不可用，已重试两次。原皮肤已保留。')
