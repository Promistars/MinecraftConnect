"""Service-account supervisor, performance samples and private link checks."""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import os, hashlib, socket, ssl, sqlite3, subprocess, time, fcntl, json, re, stat

ROOT=Path.cwd()
STATE=ROOT/'friendsmc-state'
LOG=ROOT/'fabric-console.log'
FIFO=ROOT/'paper-console.fifo'
BACKUP=Path('/run/friendsmc-recovery.json')
ARGS='./java25/bin/java -XX:ActiveProcessorCount=8 -Xms1G -Xmx4G -jar fabric-26.4/fabric-server-launch.jar nogui'.split()
ROUTES={'线路一':('relay.example.com',25569),'线路二':('relay2.example.com',25569),'线路三':('relay3.example.com',25569)}
PIN='REPLACE_WITH_CERTIFICATE_SHA256'

def read(p):
    try:return json.loads(p.read_bytes())
    except (ValueError,OSError):return {}

def put(p,data):
    tmp=p.with_suffix('.next')
    tmp.write_text(json.dumps(data,ensure_ascii=False))
    tmp.replace(p)

def game():
    for process in Path('/proc').glob('[0-9]*'):
        try:
            if process.stat().st_uid!=os.getuid() or not (process/'cwd').samefile(ROOT):continue
            parts=(process/'cmdline').read_bytes().split(b'\0')
            if b'fabric-26.4/fabric-server-launch.jar' in parts and parts[0].endswith(b'/java'):
                return int(process.name)
        except OSError:continue
    return None

def command(s):
    with os.fdopen(os.open(FIFO,os.O_WRONLY|os.O_NONBLOCK),'wb') as f:f.write((s+'\n').encode())

def empty():
    if (STATE/'maintenance.cancel').exists():return False
    with LOG.open('rb') as f:
        f.seek(0,2);command('list')
        buf=b''
        for i in range(40):
            time.sleep(.1);buf+=f.read(65536)
            if b'joined the game' in buf:return False
            if re.search(rb'\[Server thread/INFO\]: System chat: There are 0 of a max of \d+ players online: *\r?\n',buf):return True
        return False

def start():
    if not stat.S_ISFIFO(FIFO.stat().st_mode) or not (ROOT/'world/level.dat').is_file():
        raise RuntimeError('refusing to create an empty world')
    with (ROOT/'world/session.lock').open('rb') as f:
        fcntl.lockf(f,fcntl.LOCK_SH|fcntl.LOCK_NB)
    if game():raise RuntimeError('already running')
    with LOG.open('ab',buffering=0) as output,FIFO.open('rb+',buffering=0) as stream:
        return subprocess.Popen(ARGS,stdin=stream,stdout=output,stderr=output,start_new_session=True)

def probe(item):
    # Round trip from the game host through the public relay to our TLS terminator.
    name,address=item
    try:
        ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        ctx.check_hostname=False
        ctx.verify_mode=ssl.CERT_NONE
        ctx.minimum_version=ssl.TLSVersion.TLSv1_2
        with socket.create_connection(address,timeout=3) as s:
            begin=time.monotonic()
            with ctx.wrap_socket(s,server_hostname='mc-relay') as tls:
                if hashlib.sha256(tls.getpeercert(True)).hexdigest().upper()!=PIN:return name,None
                return name,round((time.monotonic()-begin)*1000)
    except OSError:return name,None

def backup_requested():
    req=STATE/'backup.request'
    req.touch()
    return req.stat().st_mtime_ns//1000000

def loop():
    child=None
    pid=game()
    offset=LOG.stat().st_size
    restarts=read(STATE/'keeper.json').get('starts',[])
    next_start=0
    planned=False
    stopping=False
    pending=STATE/'maintenance.json'
    cancel=STATE/'maintenance.cancel'
    hold=STATE/'manual-stop'
    idle_since=0
    routes={}
    next_probe=next_sample=0
    activity=read(STATE/'keeper.json').get('events',[])[-50:]
    crashed=False
    pool=ThreadPoolExecutor(3)
    checks=[]
    db=sqlite3.connect(STATE/'metrics.db',timeout=3)
    db.execute('CREATE TABLE IF NOT EXISTS samples(at INTEGER PRIMARY KEY,body TEXT)')
    while True:
        now=int(time.time())
        if child and child.poll() is not None:child=None
        with LOG.open('rb') as stream:
            if stream.seek(0,2)<offset:offset=0
            stream.seek(offset);batch=stream.read(1048576).decode(errors='replace');offset=stream.tell()
        for line in batch.splitlines():
            if '[Server thread/INFO]: Stopping server' in line:stopping=True
            if 'Starting minecraft server version' in line:stopping=crashed=False
            if any(x in line for x in ('Encountered an unexpected exception','This crash report has been saved','OutOfMemoryError')):crashed=True
            if '[Server thread/INFO]:' not in line:continue
            if ' joined the game' in line:idle_since=0
            if ' lost connection: ' in line:
                reason=line.split(' lost connection: ',1)[1]
                reason={'Timed out':'超时','Disconnected':'客户端断开','Server closed':'正常停服'}.get(reason,'其他断开')
                activity.append([now,reason])
        live=game()
        if pid and not live:
            if stopping and not planned and not crashed:
                hold.touch()
                activity.append([now,'手动停服'])
            else:
                activity.append([now,'维护重启' if planned else '异常退出'])
                next_start=now+(2 if planned else 10)
            planned=stopping=crashed=False
        if live and not pid and hold.exists():hold.unlink()
        pid=live
        restarts=[x for x in restarts if x>now-600]
        if not pid and not hold.exists() and now>=next_start and len(restarts)<3:
            restarts.append(now)
            next_start=now+30
            try:
                child=start();pid=child.pid
                print('game started',pid)
            except (OSError,RuntimeError) as exc:print('game start failed',type(exc).__name__)
        if checks and all(f.done() for f in checks):
            routes=dict(f.result() for f in checks);checks=[]
        if now>=next_probe and not checks and re.fullmatch('[0-9A-F]{64}',PIN):
            checks=[pool.submit(probe,item) for item in ROUTES.items()]
            next_probe=now+90
        pulse=read(STATE/'pulse.json')
        fresh=bool(pid and now-pulse.get('at',0)<18)
        if now>=next_sample:
            sample={k:v for k,v in pulse.items() if k!='players'} if fresh else {}
            sample.update(at=now,routes=routes,online=len(pulse.get('players',{})) if fresh else None)
            with db:
                db.execute('INSERT OR REPLACE INTO samples VALUES (?,?)',(now,json.dumps(sample)))
                db.execute('DELETE FROM samples WHERE at<?',(now-86400*7,))
            next_sample=now+30
        if cancel.exists():
            pending.unlink(missing_ok=True);cancel.unlink(missing_ok=True);idle_since=0
        if pending.exists() and not planned:
            job=read(pending)
            if not fresh or pulse.get('players') or ' joined the game' in batch:
                idle_since=0
                if job.get('request') and pending.exists() and not cancel.exists():
                    put(pending,dict(at=now))
            elif not idle_since:idle_since=now
            elif now-idle_since>=60 and empty():
                report=read(BACKUP)
                if not job.get('request'):
                    put(pending,dict(request=backup_requested()))
                elif report.get('completed',0)>=job['request'] and report.get('records'):
                    if now-report['records'][0]['at']>180:
                        put(pending,dict(request=backup_requested()))
                    elif empty() and pending.exists() and not cancel.exists():
                        command('stop');planned=True
                        pending.unlink(missing_ok=True);idle_since=0
        elif not pending.exists() or not fresh:idle_since=0
        activity=activity[-50:]
        put(STATE/'keeper.json',dict(at=now,pid=pid,starts=restarts,routes=routes,events=activity,
                                     hold=hold.exists(),maintenance=pending.exists(),ready=fresh))
        time.sleep(3)

if __name__=='__main__':
    os.umask(0o077)
    STATE.mkdir(exist_ok=True)
    with (STATE/'keeper.lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        loop()
