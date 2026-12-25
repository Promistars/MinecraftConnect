"""World-only restore. Installed beside the backup daemon, executed without privileges."""
import fcntl, gzip, hashlib, json, os, re, shutil, socket, stat, sys, tarfile, tempfile, time
from pathlib import Path
from datetime import datetime, timedelta, timezone

ROOT=Path.cwd()
STATE=ROOT/'friendsmc-state'
JOB=STATE/'restore.json'
PENDING=STATE/'restore.pending'
WORLD=ROOT/'world'
HOLD=STATE/'manual-stop'
TZ=timezone(timedelta(hours=8))


def ensure(ok, reason):
    if not ok:raise RuntimeError(reason)


def read(path):
    if not path.exists():return {}
    ensure(not path.is_symlink() and path.stat().st_size<4096,'invalid job file')
    return json.loads(path.read_bytes())


def phase(job, step, **details):
    ensure(read(JOB).get('id')==job['id'],'different job')
    job.update(step=step,updated=int(time.time()),**details)
    with tempfile.NamedTemporaryFile(dir=STATE,delete=False,mode='w') as f:
        json.dump(job,f)
        f.flush()
        os.fsync(f.fileno())
    os.replace(f.name,JOB)


def claim():
    job=read(JOB)
    PENDING.unlink()
    try:
        ensure(job['step']=='queued' and -2<=time.time()-job['created']<=120,'expired request')
        ensure(re.fullmatch('[a-f0-9]{24}',job['id']) and
               re.fullmatch('mc-[0-9]{8}T[0-9]{6}Z',job['snapshot']),'invalid request')
        phase(job,'verifying')
        print(json.dumps([job['id'],job['snapshot']]),flush=True)
    except Exception:
        if job.get('step')=='queued':phase(job,'failed')
        raise


def checksum(path):
    h=hashlib.sha256()
    with path.open('rb') as f:
        for chunk in iter(lambda:f.read(1024*1024),b''):h.update(chunk)
    return h.digest()


def extract(stream, work):
    work.mkdir(mode=0o700)
    digests={}
    with tarfile.open(fileobj=stream,mode='r|gz') as tar:
        for item in tar:
            path=Path(item.name)
            if path.parts[:2]!=('MineCraft','world'):continue
            ensure('..' not in path.parts and (item.isdir() or item.isreg()),'unsafe archive entry')
            dest=work.joinpath(*path.parts[2:])
            if item.isdir():
                dest.mkdir(parents=True,exist_ok=True)
                continue
            dest.parent.mkdir(parents=True,exist_ok=True)
            with tar.extractfile(item) as src,dest.open('xb') as out:
                shutil.copyfileobj(src,out,1024*1024)
            ensure(dest.stat().st_size==item.size,'truncated file')
            os.utime(dest,(item.mtime,item.mtime))
            digests[dest.relative_to(work)]=checksum(dest)
    ensure((work/'session.lock').is_file() and (work/'players/data').is_dir(),'incomplete world')
    ensure(gzip.decompress((work/'level.dat').read_bytes())[:1]==b'\x0a','bad world metadata')
    for dim in ['overworld','the_nether','the_end']:
        ensure(any((work/'dimensions/minecraft'/dim).rglob('*.mca')),'incomplete dimensions')
    for name in ('scripts','datapacks'):(work/name).mkdir(exist_ok=True)
    return digests


def validate(folder,expected):
    actual={}
    for path in folder.rglob('*'):
        ensure(not path.is_symlink(),'unexpected symbolic link')
        if path.is_file():actual[path.relative_to(folder)]=checksum(path)
    ensure(actual==expected,'world file mismatch')


def wait(fn,seconds):
    end=time.monotonic()+seconds
    while time.monotonic()<end:
        if fn():return
        time.sleep(.25)
    raise TimeoutError('server response timeout')


def pending_conflict(k,job):
    guard=k.read(STATE/'keeper.json')
    ensure(k.game()==job['pid'] and guard.get('ready') and guard.get('pid')==job['pid'],'game changed')
    ensure(not any((STATE/n).exists() for n in ('manual-stop','maintenance.json','maintenance.cancel','roles.pending')),'maintenance')
    ensure((WORLD/'level.dat').is_file() and WORLD.resolve()==WORLD,'world missing')
    r=k.read(k.BACKUP)
    request=STATE/'backup.request'
    ensure(r.get('state') in ('ready','deferred') and
           (not request.exists() or request.stat().st_mtime_ns//1000000<=r['completed']),'busy')
    ensure(any(x['snapshot']==job['snapshot'] and x['size']==job['size'] for x in r['records']),'snapshot unavailable')


def command(k,cmd,expected):
    with k.LOG.open('rb') as log:
        log.seek(0,2)
        k.command(cmd)
        start=log.tell()
        def confirmed():
            log.seek(start)
            return expected.encode() in log.read()
        wait(confirmed,70 if cmd=='save-all flush' else 8)


def say(k,text):
    command(k,'say '+text,text)


def start(k):
    offset=k.LOG.stat().st_size
    began=int(time.time())
    proc=k.start()
    def done():
        ensure(proc.poll() is None,'game exited')
        with k.LOG.open('rb') as f:
            f.seek(offset)
            return b'Done (' in f.read()
    wait(done,165)
    wait(lambda:k.game()==proc.pid and k.read(STATE/'keeper.json').get('ready') and
         k.read(STATE/'pulse.json').get('at',0)>=began and not HOLD.exists(),45)
    with socket.create_connection(('127.0.0.1',25566),timeout=5):pass


def countdown(k,job):
    label=datetime.fromtimestamp(job['savedAt'],TZ).strftime('%m-%d %H:%M:%S')
    say(k,'[回档] 60 秒后恢复至中国标准时间 '+label+' 的世界及玩家存档。之后的进度会回退，请暂停操作并退出。')
    deadline=time.monotonic()+60
    phase(job,'countdown',deadline=int(time.time())+60)
    for n in (30,10,5,3,2,1,0):
        time.sleep(max(0,deadline-n-time.monotonic()))
        if n:say(k,'[回档] 还有 '+str(n)+' 秒停服。')


def retained(folder):
    base=ROOT/'isolated-tests'
    ensure(base.resolve()==base and folder.parent==base and folder.resolve()==folder,'invalid retention path')
    old=folder/'world-before'
    ensure(old.resolve()==old and old.is_dir() and not os.path.ismount(old),'unsafe previous world')
    s=old.stat()
    ensure(s.st_uid==os.getuid() and s.st_dev==WORLD.stat().st_dev and not old.samefile(WORLD),'unsafe owner')
    for name in ('level.dat','session.lock'):
        p=old/name
        ensure(p.resolve()==p and p.is_file() and not p.samefile(WORLD/name),'invalid previous world')
    return dict(folder=folder.name,inode=s.st_ino,level=checksum(old/'level.dat').hex())


def register(folder):
    marker=folder/'retained.json'
    data=retained(folder)
    with marker.open('x') as f:
        json.dump(data,f)
        f.flush()
        os.fsync(f.fileno())


def prune(folder):
    # Only successful switches write this receipt. Never select a directory by age.
    ensure(read(folder/'retained.json')==retained(folder),'missing latest world')
    for other in folder.parent.iterdir():
        if other==folder or other.is_symlink() or not other.is_dir():continue
        marker=other/'retained.json'
        if not marker.is_file() or marker.is_symlink():continue
        try:
            if set(p.name for p in other.iterdir())!={'retained.json','world-before'}:continue
            if not other.name.startswith('web-restore-mc-'):continue
            if read(marker)!=retained(other):continue
            old=other/'world-before'
            with (old/'session.lock').open('rb+') as lock:
                fcntl.lockf(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
                ensure(shutil.rmtree.avoids_symlink_attacks,'requires fd-safe cleanup')
                dev=old.stat().st_dev
                for p in old.rglob('*'):
                    info=p.lstat()
                    ensure(info.st_dev==dev and (stat.S_ISREG(info.st_mode)
                           or (stat.S_ISDIR(info.st_mode) and not os.path.ismount(p))),'unsafe contents')
                ensure(read(marker)==retained(other) and read(folder/'retained.json')==retained(folder),'world changed')
                shutil.rmtree(old)
            marker.unlink()
            other.rmdir()
            print('retired previous world',other.name,flush=True)
        except Exception as exc:
            print('retention skipped',other.name,type(exc).__name__,flush=True)


def switch(k,job,folder,expected):
    work=folder/'incoming'
    old=folder/'world-before'
    ensure(folder.resolve()==folder and not os.path.lexists(old),'invalid staging directory')
    ensure(work.stat().st_dev==WORLD.stat().st_dev,'mount mismatch')
    pending_conflict(k,job)
    try:
        countdown(k,job)
        pending_conflict(k,job)
        phase(job,'saving')
        command(k,'save-all flush','Saved the game')
        pending_conflict(k,job)
    except Exception:
        try:k.command('say [回档] 检查未通过，已取消切换。')
        except OSError:pass
        raise
    phase(job,'stopping')
    k.command('stop')
    try:
        wait(lambda:k.game() is None,115)
        wait(HOLD.exists,20)
        ensure(not k.game() and WORLD.resolve()==WORLD and work.resolve()==work,'game still running')
        with (WORLD/'session.lock').open('rb') as f:fcntl.lockf(f,fcntl.LOCK_SH|fcntl.LOCK_NB)
        phase(job,'switching')
        os.rename(WORLD,old)
        os.rename(work,WORLD)
        validate(WORLD,expected)
        phase(job,'starting')
        start(k)
    except Exception:
        if k.game() is None and HOLD.exists():
            if old.is_dir():
                if WORLD.is_dir():os.rename(WORLD,folder/'world-start-failed')
                os.rename(old,WORLD)
            start(k)
            phase(job,'reverted')
        else:
            phase(job,'inspect')
        raise
    try:
        register(folder)
        prune(folder)
    except Exception as exc:
        print('retention deferred',type(exc).__name__,flush=True)
    phase(job,'done')
    try:k.command('say [回档完成] 世界及玩家进度已恢复，可以重新加入。')
    except OSError:pass


def apply(k,job,stream):
    pending_conflict(k,job)
    base=ROOT/'isolated-tests'
    ensure(base.resolve()==base and base.is_dir() and base.stat().st_uid==os.getuid(),'unsafe staging')
    phase(job,'extracting')
    folder=Path(tempfile.mkdtemp(dir=base,prefix='web-restore-'+job['snapshot']+'-'))
    work=folder/'incoming'
    try:
        expected=extract(stream,work)
        validate(work,expected)
        job['savedAt']=int((work/'level.dat').stat().st_mtime)
        print('verified',len(expected),'files',folder.name,flush=True)
        switch(k,job,folder,expected)
    finally:
        if work.is_dir() and work.resolve()==work and not (folder/'world-before').exists():
            shutil.rmtree(work)


if __name__=='__main__':
    os.umask(0o077)
    ensure(os.geteuid()!=0 and STATE.resolve()==STATE,'run as the game user')
    if sys.argv[1:]==['claim']:
        claim()
    else:
        op,ident=sys.argv[1:]
        job=read(JOB)
        ensure(job['id']==ident,'stale job')
        if op=='failed':
            if job['step'] not in ('done','reverted','inspect'):
                phase(job,'inspect' if job['step'] in ('stopping','switching','starting') else 'failed')
        elif op=='apply':
            ensure(job['step']=='verifying','already handled')
            sys.path.insert(0,str(ROOT/'ops'))
            import keeper
            apply(keeper,job,sys.stdin.buffer)
        else:raise ValueError('invalid operation')
