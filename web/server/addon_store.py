"""Owner-managed additions. Nothing from an uploaded archive is executed during inspection."""
import asyncio, base64, contextlib, hashlib, io, json, os, re, shutil, stat, subprocess
import tempfile, time, urllib.parse, urllib.request, zipfile
from pathlib import Path
from aiohttp import web
import closet as auth

WEB=Path(__file__).resolve().parent
HOME=WEB.parent
STORE=HOME/'community'/'addons'
MODS=HOME/'mods'
GAME='26.4'
FORMAT=(104,0)
LOADER='0.20.1'
LOADER_JAR=HOME/'fabric-26.4/libraries/net/fabricmc/fabric-loader'/LOADER/('fabric-loader-'+LOADER+'.jar')
JAVA=HOME/'java25/bin/java'
BASE=WEB/'clientmods.manifest'
LIMIT=96*1024**2
POOL=768*1024**2
BLOCKED={'nemos_inventory_sorting','immersiveminimaps','litematica_printer','optifabric','embeddium','canvas','vulkanmod','friendsmc_layers'}
ADMIN={'addon-list','addon-search','addon-versions','addon-fetch','addon-upload','addon-apply','addon-remove','addon-discard'}
DEVICE={'addon-release','addon-file'}
gate=asyncio.Lock()
imports=asyncio.Semaphore(2)
base_cache={}
class Invalid(Exception):pass
def check(test,reason='请检查参数后重试。'):
    if not test:raise Invalid(reason)

def ident(x):
    check(isinstance(x,str) and re.fullmatch('[a-zA-Z0-9]{1,32}',x))
    return x

def short(x,n=78):
    return ' '.join(str(x).split())[:n]

def digest(data):return hashlib.sha512(data).hexdigest()
def encode(v):return json.dumps(v,ensure_ascii=False,separators=(',',':')).encode()
def atomic(path,data):
    with tempfile.NamedTemporaryFile(dir=path.parent,delete=False) as f:
        tmp=Path(f.name)
        try:
            f.write(data);f.flush();os.fsync(f.fileno())
        except Exception:
            tmp.unlink(missing_ok=True)
            raise
    try:os.replace(tmp,path)
    finally:tmp.unlink(missing_ok=True)

def folder():
    check(STORE.resolve()==STORE and MODS.resolve()==MODS,'目录异常，已暂停资源操作。')
    STORE.mkdir(mode=0o700,parents=True,exist_ok=True)
    check(STORE.stat().st_uid==os.getuid() and not STORE.stat().st_mode&0o077,'请检查资源目录权限。')
    return STORE

def blob(sha):
    check(isinstance(sha,str) and re.fullmatch('[0-9a-f]{128}',sha))
    p=STORE/sha
    check(not p.is_symlink())
    return p

def signed(revision,items):
    from cryptography.hazmat.primitives import hashes,serialization
    from cryptography.hazmat.primitives.asymmetric import padding
    path=STORE/'signing.pem'
    check(not path.is_symlink() and path.is_file() and path.stat().st_uid==os.getuid() and not path.stat().st_mode&0o077,'签名组件不可用。')
    key=serialization.load_pem_private_key(path.read_bytes(),password=None)
    files=[{k:v[k] for k in ('kind','id','title','version','size','sha','filename')}
           for v in items if v['target'] in ('client','both')]
    message='FriendsMC.Addons.1|'+str(revision)+'|'+base64.b64encode(encode(dict(game=GAME,files=files))).decode()
    sig=key.sign(message.encode('ascii'),padding.PKCS1v15(),hashes.SHA256())
    return message+'|'+base64.b64encode(sig).decode()

def read():
    path=folder()/'catalog.json'
    check(not path.is_symlink())
    if not path.exists():
        atomic(path,encode(dict(revision=1,items=[],drafts=[],release=signed(1,[]))))
    return json.loads(path.read_bytes())

def view(db):
    return {k:db[k] for k in ('revision','items','drafts')}

def save(db):
    atomic(STORE/'catalog.json',encode(db))
    return view(db)

def clean(db):
    keep={x['sha'] for x in db['items']+db['drafts']}
    for p in STORE.iterdir():
        if p.name not in keep and re.fullmatch('[a-f0-9]{128}',p.name) and p.is_file() and not p.is_symlink():
            with contextlib.suppress(OSError):p.unlink()

def metadata(z,name):
    check(z.getinfo(name).file_size<=524288,'元数据太大。')
    obj=json.loads(z.read(name).decode('utf-8-sig'))
    check(isinstance(obj,dict),'描述文件格式错误。')
    return obj

def packrange(value):
    if type(value) is int:return value,0
    check(isinstance(value,list) and 1<=len(value)<=2 and all(type(t) is int for t in value),'材质包版本字段无效。')
    return value[0],value[1] if len(value)>1 else 0

def manifest(z):
    m=metadata(z,'fabric.mod.json')
    check(isinstance(m.get('id'),str) and re.fullmatch('[a-z][a-z0-9_-]{1,63}',m['id']),'Fabric 模组 ID 无效。')
    check(isinstance(m.get('version'),str) and 0<len(m['version'])<=128,'缺少模组版本。')
    return m

def nested(z,m,depth=0,budget=None):
    if budget is None:budget=[128*1024**2,256]
    yield m
    if depth>=4:return
    for item in m.get('jars',[]):
        name=item['file']
        budget[0]-=z.getinfo(name).file_size;budget[1]-=1
        check(min(budget)>=0,'内嵌依赖过多。')
        with zipfile.ZipFile(io.BytesIO(z.read(name))) as inner:
            if 'fabric.mod.json' in inner.namelist():
                yield from nested(inner,manifest(inner),depth+1,budget)

def records(source):
    with zipfile.ZipFile(source) as z:return list(nested(z,manifest(z)))

def inspect_archive(raw,name,source=None):
    check(0<len(raw)<=LIMIT,'文件需小于等于 96 MiB。')
    check(name and len(name)<=230 and not re.search(r'[/\\\x00-\x1f]',name),'文件名无效。')
    check(raw.startswith(b'PK\x03\x04'),'请提供完整的 ZIP 或 JAR 文件。')
    with zipfile.ZipFile(io.BytesIO(raw)) as z:
        names=z.namelist()
        check(len(names)<=50000 and len(names)==len(set(names)),'压缩包存在重名或文件过多。')
        check(sum(f.file_size for f in z.infolist())<=512*1024**2,'解压后超过 512 MiB。')
        for f in z.infolist():
            check(not (f.flag_bits&1) and not stat.S_ISLNK(f.external_attr>>16) and f.compress_type in (0,8)
                  and not re.search(r'(^/|\\|:|(^|/)\.\.(/|$))',f.filename),'不支持加密、链接或异常路径。')
        check(z.testzip() is None,'压缩包校验失败。')
        common=dict(sha=digest(raw),size=len(raw),at=int(time.time()),name=short(name,160),
                    source=source['slug'] if source else '',note='',error='',depends=[])
        if 'fabric.mod.json' in names:
            m=manifest(z)
            side=m.get('environment','*')
            check(side in ('server','client','*'),'无法识别 Fabric 运行环境。')
            targets=['client','server','both'] if side=='*' else [side]
            if source:
                check(source['project_type']=='mod','来源类型和文件不一致。')
                if source['server_side']=='unsupported':targets=[v for v in targets if v=='client']
                if source['client_side']=='unsupported':targets=[v for v in targets if v=='server']
            check(targets,'平台与文件的运行环境不一致。')
            dep=m.get('depends',{})
            check(isinstance(dep,dict) and len(dep)<=256,'依赖声明格式无效。')
            for depid in dep:check(isinstance(depid,str) and len(depid)<=80)
            common['depends']=[short(k) for k in dep if k not in ('minecraft','fabricloader','java')]
            common['requirement']=short(dep.get('minecraft','未声明游戏版本'),110)
            if 'minecraft' not in dep:common['note']='文件未声明游戏版本，请自行确认支持 26.4。'
            if m['id'] in BLOCKED:common['error']='该模组与基础整合包冲突或已停用。'
            if source:
                for side_name in ('server','client'):
                    if source[side_name+'_side']=='required':
                        targets=[v for v in targets if v in (side_name,'both')]
                check(targets,'平台要求的安装范围与文件不一致。')
            return dict(common,kind='mod',id=m['id'],title=short(m.get('name') or m['id']),
                        version=short(m['version'],128),targets=targets,filename='server-'+m['id']+'.jar')
        if 'pack.mcmeta' in names and any(k.startswith('assets/') for k in names):
            check(not source or source['project_type']=='resourcepack','来源类型和文件不一致。')
            check(not any(n.lower().endswith(('.class','.jar','.exe','.dll','.bat','.ps1','.cmd')) for n in names),
                  '材质包中不允许包含程序。')
            pack=metadata(z,'pack.mcmeta')['pack']
            if 'min_format' in pack and 'max_format' in pack:
                low,high=packrange(pack['min_format']),packrange(pack['max_format'])
            else:
                low=high=packrange(pack.get('pack_format'))
                bounds=pack.get('supported_formats')
                if isinstance(bounds,dict):low,high=packrange(bounds['min_inclusive']),packrange(bounds['max_inclusive'])
                elif isinstance(bounds,list) and len(bounds)==2:low,high=map(packrange,bounds)
            label=lambda v:'.'.join(map(str,v))
            version=label(low) if low==high else label(low)+' – '+label(high)
            if not low<=FORMAT<=high:common['error']='此材质包不支持 26.4 的资源格式 104.0。'
            title=short(source['title'] if source else Path(name).stem,54)
            code=hashlib.sha256(('project:'+source['id'] if source else 'file:'+title).encode()).hexdigest()[:16]
            plain=re.sub(r'[^a-zA-Z0-9_\u4e00-\u9fff-]','_',title)[:32]
            return dict(common,kind='pack',id=code,title=title,version=version,requirement='资源格式 '+version,
                        targets=['client'],filename='ServerPack-'+plain+'-'+code+'.zip')
        if 'META-INF/neoforge.mods.toml' in names or 'META-INF/mods.toml' in names:
            raise Invalid('识别到 Forge / NeoForge 模组。本服只支持 Fabric 26.4。')
        if 'quilt.mod.json' in names:raise Invalid('识别到 Quilt 模组，请选择 Fabric 版本。')
        if 'pack.mcmeta' in names:raise Invalid('缺少 assets 目录，数据包不能作为材质包安装。')
        raise Invalid('未识别模组或材质包。请检查压缩包根目录是否有 fabric.mod.json 或 pack.mcmeta。')

def baseline(side,managed):
    # Only read metadata. No uploaded archive is added to the checker classpath.
    if side=='client':
        _,_,packed,_,_=BASE.read_bytes().strip().split(b'|')
        with zipfile.ZipFile(io.BytesIO(base64.b64decode(packed))) as z:
            files=json.loads(z.read('modrinth.index.json'))['files']
        paths=[WEB/'mod-mirror'/(e['hashes']['sha512']+'.jar') for e in files]
    else:
        paths=sorted(p for p in MODS.glob('*.jar') if p not in managed)
    out=[]
    for p in paths:
        check(p.is_file() and not p.is_symlink(),'基础模组目录不完整，请稍后重试。')
        s=p.stat()
        key=(s.st_ino,s.st_mtime_ns,s.st_size)
        if p not in base_cache or base_cache[p][0]!=key:
            base_cache[p]=(key,records(p))
        out.extend(base_cache[p][1])
    return out

def constraints(tests):
    if not tests:return []
    pairs=[]
    for ver,rule in tests:
        check(all(isinstance(x,str) and len(x)<=256 and not re.search(r'[\x00-\x1f]',x) for x in (ver,rule)),'版本表达式无效。')
        pairs.append(ver+'\t'+rule+'\n')
    check(len(pairs)<=3000,'依赖表达式过多。')
    cmd=[JAVA,'-Xmx64m','-XX:ActiveProcessorCount=1','-cp',os.pathsep.join(map(str,[WEB,LOADER_JAR])),'CheckVersions']
    result=subprocess.run(cmd,input=''.join(pairs).encode(),stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,
                          cwd=WEB,timeout=12,check=True).stdout.decode('ascii').splitlines()
    check(len(result)==len(pairs) and all(x in ('Y','N') for x in result),'Fabric 无法解析版本范围，请核对文件。')
    return [x=='Y' for x in result]

def sides(item):
    return ('client','server') if item['target']=='both' else (item['target'],)

def problems(db,items,side):
    name='客户端' if side=='client' else '服务端'
    managed={server_path(i) for i in db['items'] if i['kind']=='mod' and 'server' in sides(i)}
    base=baseline(side,managed)
    versions={'minecraft':GAME,'fabricloader':LOADER,'java':'25'}
    def include(m):
        versions[m['id']]=m['version']
        for alias in m.get('provides',[]):versions.setdefault(alias,m['version'])
    for m in base:include(m)
    added=[]
    errors=[]
    for i in items:
        if i['kind']!='mod' or side not in sides(i):continue
        allmods=records(blob(i['sha']))
        if i['id'] in versions:errors.append('已由基础整合包或其他模组提供 '+i['id'])
        for m in allmods:
            if m.get('environment','*') in (side,'*') and m['id'] not in versions:include(m)
        added.append(allmods[0])
    tests=[];checks=[]
    for m in added+base:
        for section in (('depends','breaks') if m in added else ('breaks',)):
            for dep,rules in m.get(section,{}).items():
                if section=='breaks' and dep not in {x['id'] for x in added} and m not in added:continue
                if dep not in versions:
                    if section=='depends':errors.append(m['id']+' 缺少前置 '+dep+' '+short(rules))
                    continue
                begin=len(tests)
                for rule in (rules if isinstance(rules,list) else [rules]):tests.append((versions[dep],rule))
                checks.append((begin,len(tests),section,dep,m['id'],short(rules)))
    matches=constraints(tests)
    for a,b,section,dep,mid,rule in checks:
        if any(matches[a:b])==(section=='breaks'):
            errors.append(mid+(' 与下列版本冲突 ' if section=='breaks' else ' 需要 ')+dep+' '+rule+'，现有 '+versions[dep])
    return [name+' · '+e for e in errors[:8]]

def server_path(item):
    check(item['kind']=='mod' and re.fullmatch('[a-z][a-z0-9_-]{1,63}',item['id']))
    return MODS/('dashboard-'+item['id']+'.jar')

def replace_items(db,item):
    return [a for a in db['items'] if (a['id'],a['kind'])!=(item['id'],item['kind'])]

def preview(db,draft,previous=None):
    i=dict(draft)
    i['issues']={}
    prior=next((x for x in db['items'] if x['kind']==i['kind'] and x['id']==i['id']),None)
    i['replace']=prior['name'] if prior else None
    i['previousServer']=bool(prior and 'server' in sides(prior))
    i['previousClient']=bool(prior and 'client' in sides(prior))
    if i['kind']=='mod' and not i['error']:
        for side in ('client','server'):
            if side in i['targets'] or 'both' in i['targets']:
                i['issues'][side]=problems(previous or db,replace_items(db,i)+[dict(i,target=side)],side)
    return i

def stage(raw,name,source=None):
    file=inspect_archive(raw,name,source)
    db=read()
    check(len(db['drafts'])<12,'最多暂存 12 项，请先安装或丢弃。')
    sha=file['sha']
    check(not any(d['sha']==sha for d in db['drafts']),'相同文件已在待确认列表里。')
    check(not any(x['sha']==sha and (x['id'],x['kind'])!=(file['id'],file['kind']) for x in db['items']),
          '相同内容已发布，请在已发布列表中查看。')
    current={x['sha']:x['size'] for x in db['items']+db['drafts']}
    current[sha]=len(raw)
    check(sum(current.values())<=POOL,'资源总量超过 768 MiB，请移除不再使用的资源。')
    if not blob(sha).exists():atomic(blob(sha),raw)
    try:
        check(digest(blob(sha).read_bytes())==sha,'暂存文件校验失败。')
        db['drafts'].append(preview(db,file))
        return save(db)
    except Exception:
        clean(read())
        raise

def store_server(p,i):
    if i is None:p.unlink()
    else:
        raw=blob(i['sha']).read_bytes()
        check(digest(raw)==i['sha'],'服务端文件校验失败。')
        atomic(p,raw)

def change(op,body):
    db=read()
    remove=op=='addon-remove'
    discard=op=='addon-discard'
    check(set(body)==({'sha','revision'} if remove or discard else {'sha','target','revision'}))
    check(db['revision']==body['revision'],'资源列表已更新，请刷新后重试。')
    group='items' if remove else 'drafts'
    i=next((x for x in db[group] if x['sha']==body['sha']),None)
    check(i,'资源已变化，请刷新。')
    if discard:
        db['drafts'].remove(i)
        result=save(db);clean(db)
        return result
    items=replace_items(db,i)
    old=next((a for a in db['items'] if a not in items),None)
    new=None
    if not remove:
        check(not i['error'] and body['target'] in i['targets'],'运行环境不匹配。')
        check(digest(blob(i['sha']).read_bytes())==i['sha'],'暂存文件校验失败。')
        new={k:v for k,v in i.items() if k not in ('issues','replace','previousClient','previousServer')}
        new.update(target=body['target'],at=int(time.time()))
        if old and new['kind']=='pack':new['filename']=old['filename']
        items.append(new)
        db['drafts'].remove(i)
    check(len(items)<=64,'最多管理 64 项附加资源。')
    before=old if old and 'server' in sides(old) else None
    after=new if new and 'server' in sides(new) else None
    if i['kind']=='mod':
        for side in set(sides(old) if old else ())|set(sides(new) if new else ()):
            bad=problems(db,items,side)
            check(not bad,'；'.join(bad))
    for t in ('client','server'):
        if any(x['kind']=='mod' and t in sides(x) for x in (old,new) if x):
            check(not (HOME/'friendsmc-state'/'maintenance.json').exists(),'请等维护结束后再操作。')
    rev=db['revision']+1
    payload=signed(rev,items)
    if before or after:
        p=server_path(i)
        if before:
            check(not p.is_symlink() and p.is_file() and digest(p.read_bytes())==before['sha']
                  and digest(blob(before['sha']).read_bytes())==before['sha'],'服务端文件已变更，已保留现场。')
        else:check(not os.path.lexists(p),'服务端同名文件已存在，不会覆盖。')
    old_db=dict(db)
    db.update(revision=rev,items=items,release=payload)
    db['drafts']=[preview(db,d,old_db) for d in db['drafts']]
    if before or after:store_server(p,after)
    try:result=save(db)
    except Exception:
        if before or after:store_server(p,before)
        raise
    clean(db)
    return result

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self,*args):return None

def fetch(url,limit):
    req=urllib.request.Request(url,headers={'User-Agent':'MinecraftConnect/26.4 (owner dashboard)'})
    client=urllib.request.build_opener(urllib.request.ProxyHandler({}),NoRedirect())
    with client.open(req,timeout=18) as r:
        check(r.status==200,'资源下载未完成。')
        data=r.read(limit+1)
        check(0<len(data)<=limit,'文件过大或响应为空。')
        return data

def api(path,**params):
    query='?'+urllib.parse.urlencode(params) if params else ''
    return json.loads(fetch('https://api.modrinth.com/v2/'+path+query,4*1024**2))

def project(p):
    check(p['project_type'] in ('mod','resourcepack'),'不支持此资源类型。')
    return dict(id=ident(p['id'] if 'id' in p else p['project_id']),title=short(p['title']),slug=short(p['slug']),
                project_type=p['project_type'],client_side=p['client_side'],server_side=p['server_side'])

def allowed(v,kind):
    return GAME in v['game_versions'] and (kind=='resourcepack' or 'fabric' in v['loaders'])

def primary(v,kind):
    ext='.jar' if kind=='mod' else '.zip'
    return next((f for f in v['files'] if f['primary'] and f['filename'].lower().endswith(ext)),None)

def search(body):
    text=body.get('query');kind=body.get('kind')
    offset=body.get('offset',0)
    check(type(offset) is int and 0<=offset<=1000)
    check(isinstance(text,str) and len(text)<=80 and kind in ('mod','resourcepack'))
    facets=[['project_type:'+kind],['versions:'+GAME]]
    if kind=='mod':facets.append(['categories:fabric'])
    result=api('search',query=text.strip(),facets=json.dumps(facets),limit=8,offset=offset,
               index='relevance' if text.strip() else 'downloads')
    rows=[dict(project(p),downloads=p['downloads'],author=short(p['author']),desc=short(p['description'],150))
          for p in result['hits'] if p['project_type']==kind]
    return dict(rows=rows,more=offset+8<min(result['total_hits'],1001))

def versions(body):
    path='project/'+ident(body.get('project'))
    info=project(api(path))
    kind=info['project_type']
    params=dict(game_versions=json.dumps([GAME]))
    if kind=='mod':params['loaders']='["fabric"]'
    options=[]
    for v in api(path+'/version',**params):
        f=primary(v,kind)
        if f and allowed(v,kind):
            options.append(dict(id=ident(v['id']),title=short(v['name']),version=short(v['version_number']),
                                name=short(f['filename'],160),size=f['size'],channel=v['version_type']))
    return dict(project=info,versions=options[:60])

def retrieve(body):
    pid=ident(body.get('project'));vid=ident(body.get('version'))
    info=project(api('project/'+pid))
    v=api('version/'+vid)
    kind=info['project_type']
    check(vid==v['id'] and pid==v['project_id']==info['id'] and allowed(v,kind),'版本与项目不匹配。')
    f=primary(v,kind)
    check(f and 0<f['size']<=LIMIT,'当前主文件不可用或超过 96 MiB。')
    url=f['url']
    u=urllib.parse.urlsplit(url)
    check(u.scheme=='https' and u.netloc=='cdn.modrinth.com' and not u.query and not u.fragment and
          u.path.startswith('/data/'+pid+'/versions/'+vid+'/'),'下载地址校验失败。')
    raw=fetch(url,f['size'])
    check(len(raw)==f['size'] and digest(raw)==f['hashes']['sha512'],'Modrinth 原始文件校验失败。')
    return raw,f['filename'],info

async def mutation(who,fn,*args):
    async with gate:
        who()
        return await asyncio.to_thread(fn,*args)

async def serve(request,op,body,who):
    try:
        if op in DEVICE:
            check(request.method=='GET')
            auth.device(request)
            async with gate:db=await asyncio.to_thread(read)
            if op=='addon-release':
                return web.Response(body=db['release'].encode('ascii'),content_type='text/plain',headers=auth.HEADERS)
            sha=request.query.get('hash')
            item=next((i for i in db['items'] if i['sha']==sha and 'client' in sides(i)),None)
            if not item:raise web.HTTPNotFound()
            return web.FileResponse(blob(sha),headers={**auth.HEADERS,'Content-Type':'application/octet-stream',
                                                   'Content-Disposition':'attachment'})
        who()
        if op=='addon-list':
            check(request.method=='GET')
            async with gate:result=view(await asyncio.to_thread(read))
        elif op in ('addon-search','addon-versions'):
            async with imports:
                result=await asyncio.to_thread(search if op=='addon-search' else versions,body)
        elif op in ('addon-upload','addon-fetch'):
            async with imports:
                if op=='addon-upload':
                    name=request.query.get('name','')
                    check(request.content_type=='application/octet-stream' and
                          not request.headers.get('Content-Encoding') and
                          (request.content_length is None or 0<request.content_length<=LIMIT),'请选择不超过 96 MiB 的文件。')
                    raw=bytearray()
                    async for chunk in request.content.iter_chunked(131072):
                        raw.extend(chunk)
                        check(len(raw)<=LIMIT,'文件超过 96 MiB。')
                    check(request.content_length is None or len(raw)==request.content_length,'上传不完整。')
                    args=(raw,name)
                else:
                    args=await asyncio.to_thread(retrieve,body)
                result=await asyncio.shield(mutation(who,stage,*args))
        else:
            result=await asyncio.shield(mutation(who,change,op,body))
        who()
        return auth.reply(result)
    except web.HTTPException:raise
    except Invalid as e:raise web.HTTPBadRequest(text=str(e))
    except (urllib.error.URLError,TimeoutError):raise web.HTTPBadGateway(text='Modrinth 连接失败，请稍后重试或直接上传文件。')
    except (zipfile.BadZipFile,KeyError,ValueError,TypeError,AttributeError,IndexError,EOFError):
        raise web.HTTPBadRequest(text='文件或平台元数据不完整，请核对版本。')
    except Exception as exc:
        print('Resource operation failed',op,type(exc).__name__,flush=True)
        raise web.HTTPServiceUnavailable(text='暂时无法处理资源，请刷新列表后再试。')
