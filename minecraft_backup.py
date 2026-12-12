"""Minecraft backup worker. Install root-owned; capture and restore smoke tests run as MineCraft."""
import fcntl
import gzip
import hashlib
import json
import os
import shutil
import sqlite3
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
from contextlib import closing
from datetime import datetime, timezone
from pathlib import Path

HOME = Path("/srv/MineCraft")
MOUNT = Path("/mnt/backups")
DEST = MOUNT / "minecraft-recovery"
KEYS = Path("/etc/minecraft-recovery")
SCRIPT = Path(__file__).resolve()
INTERVAL = 21600
KEEP = 12
STATUS = Path("/run/friendsmc-recovery.json")
REQUEST = HOME / "friendsmc-state" / "backup.request"
CONTROL = ("ops.json", "whitelist.json", "banned-ips.json", "banned-players.json",
           "usercache.json", "server.properties")
DB = "invites.sqlite3"
PREFIX = "MineCraft"


def flush_world():
    log = HOME / "fabric-console.log"
    with log.open("rb") as stream:
        stream.seek(0, 2)
        try:
            fd = os.open(HOME / "paper-console.fifo", os.O_WRONLY | os.O_NONBLOCK)
        except OSError:
            # A running server holds the Java world session's POSIX lock.
            with (HOME / "world/session.lock").open("rb") as lock:
                fcntl.lockf(lock, fcntl.LOCK_SH | fcntl.LOCK_NB)
            return
        with os.fdopen(fd, "wb") as console:
            console.write(b"save-all flush\n")
        for _ in range(240):
            if b"Saved the game" in stream.read():
                return
            time.sleep(.25)
    raise RuntimeError("Minecraft did not confirm save-all flush")


def state():
    paths = list((HOME / "world").rglob("*")) + [HOME / f for f in CONTROL]
    return {p.relative_to(HOME): (s.st_ino, s.st_size, s.st_mtime_ns)
            for p in paths if (s := p.lstat()) and not stat.S_ISDIR(s.st_mode)}


def capture():
    with tempfile.TemporaryDirectory() as tmp:
        snap = Path(tmp)
        flush_world()
        for attempt in range(3):
            before = state()
            shutil.copytree(HOME / "world", snap / "world", dirs_exist_ok=True, symlinks=True)
            for f in CONTROL:
                shutil.copy2(HOME / f, snap / f)
            with closing(sqlite3.connect((HOME / DB).as_uri()+"?mode=ro", uri=True)) as source:
                with closing(sqlite3.connect(snap / DB)) as dest:
                    source.backup(dest)
                    assert dest.execute("PRAGMA integrity_check").fetchone() == ("ok",)
            if before == state():
                break
            shutil.rmtree(snap / "world")
        else:
            raise RuntimeError("world or player files changed during capture; will retry")
        excluded = {"world", *CONTROL, DB, DB+"-wal", DB+"-shm", DB+"-journal",
                    "paper-console.fifo"}
        with gzip.GzipFile(fileobj=sys.stdout.buffer, mode="wb", compresslevel=2) as zipped, \
                tarfile.open(fileobj=zipped, mode="w|") as archive:
            for item in sorted(HOME.iterdir()):
                if item.name not in excluded:
                    archive.add(item, PREFIX+"/"+item.name)
            for item in sorted(snap.iterdir()):
                archive.add(item, PREFIX+"/"+item.name)
            archive.add(SCRIPT, "recovery/"+SCRIPT.name)
            archive.add(SCRIPT.with_name("minecraft-restore.txt"), "recovery/minecraft-restore.txt")
            archive.add(SCRIPT.with_name("minecraft-backup.conf"), "recovery/minecraft-backup.conf")


def digest_stream(stream):
    h = hashlib.sha256()
    for chunk in iter(lambda: stream.read(1024*1024), b""):
        h.update(chunk)
    return h.hexdigest()


def decrypt(archive, output):
    subprocess.run(["openssl", "cms", "-decrypt", "-binary", "-inform", "DER", "-in",
                    str(archive), "-inkey", str(KEYS/"private.pem"), "-recip",
                    str(KEYS/"recipient.pem")], stdout=output, check=True)


def snapshot():
    if not os.path.ismount(MOUNT):
        raise RuntimeError("backup mount unavailable")
    DEST.mkdir(mode=0o700, exist_ok=True)
    if DEST.is_symlink() or DEST.stat().st_uid != 0 or DEST.stat().st_mode & 0o077:
        raise RuntimeError("invalid backup destination permissions")
    tag = datetime.now(timezone.utc).strftime("mc-%Y%m%dT%H%M%SZ")
    final = DEST / tag
    with tempfile.TemporaryDirectory(dir=DEST, prefix=".building-") as tmp:
        stage = Path(tmp)
        with tempfile.TemporaryFile() as plain:
            subprocess.run(["runuser", "-u", "MineCraft", "--", "/usr/bin/python3",
                            str(SCRIPT), "capture"], stdout=plain, check=True)
            plain.seek(0)
            expected = digest_stream(plain)
            plain.seek(0)
            archive = stage/"server.cms"
            subprocess.run(["openssl","cms","-encrypt","-binary","-stream","-aes-256-cbc",
                            "-outform","DER","-out",str(archive),str(KEYS/"recipient.pem")],
                           stdin=plain, check=True)
        with tempfile.TemporaryFile() as restored:
            decrypt(archive, restored)
            restored.seek(0)
            assert digest_stream(restored) == expected
        with archive.open("rb") as stream:
            archive_hash = digest_stream(stream)
        manifest = dict(archive_sha256=archive_hash, tar_gz_sha256=expected,
                        archive_bytes=archive.stat().st_size, snapshot=tag)
        (stage/"manifest.json").write_text(json.dumps(manifest, indent=2))
        release = stage/"verified"
        release.mkdir(mode=0o700)
        for name in ("server.cms", "manifest.json"):
            (stage/name).replace(release/name)
        release.rename(final)
    print("Verified",tag,manifest["archive_bytes"],flush=True)
    for old in sorted(DEST.glob("mc-????????T??????Z"))[:-KEEP]:
        # Only prune complete snapshots from this worker with exactly its two files.
        if (not old.is_symlink() and {p.name for p in old.iterdir()}=={"manifest.json","server.cms"}
                and json.loads((old/"manifest.json").read_text())["snapshot"]==old.name):
            (old/"server.cms").unlink()
            (old/"manifest.json").unlink()
            old.rmdir()


def run():
    with open("/run/minecraft-backup.lock","a") as lock:
        fcntl.flock(lock,fcntl.LOCK_EX | fcntl.LOCK_NB)
        snapshot()


def report(state, requested, completed):
    records = []
    for directory in sorted(DEST.glob("mc-????????T??????Z"),reverse=True)[:KEEP]:
        if directory.is_symlink() or not (directory/'manifest.json').exists():
            continue
        data = json.loads((directory/'manifest.json').read_bytes())
        records.append(dict(snapshot=directory.name,at=int(directory.stat().st_mtime),
                            size=data['archive_bytes']))
    with tempfile.NamedTemporaryFile(dir=STATUS.parent,mode='w',delete=False) as f:
        json.dump(dict(state=state,requested=requested,completed=completed,records=records),f)
        os.fchmod(f.fileno(),0o644)
    os.replace(f.name,STATUS)


def watch():
    # The request is a timestamp only. No commands, paths or arguments come from the web app.
    completed = 0
    if STATUS.exists():
        completed = int(json.loads(STATUS.read_bytes()).get("completed",0))
    retry = 0
    while True:
        stamp = 0
        try:
            if REQUEST.exists():
                info = REQUEST.lstat()
                if stat.S_ISREG(info.st_mode) and info.st_mtime <= time.time()+1:
                    stamp = info.st_mtime_ns // 1000000
            recent = sorted(DEST.glob("mc-????????T??????Z"))
            age = time.time()-recent[-1].stat().st_mtime if recent else INTERVAL
            if time.time()>=retry and (age>=INTERVAL or (stamp>completed and age>=90)):
                report("running", stamp, completed)
                run()
                completed = max(completed,stamp)
                retry = 0
            state = 'failed' if time.time()<retry else ('waiting' if stamp>completed else 'ready')
            report(state,stamp,completed)
        except Exception as exc:
            print("Backup failed:",type(exc).__name__,str(exc),flush=True)
            retry=time.time()+120
            try: report("failed",stamp,completed)
            except Exception: pass
        time.sleep(10)


if __name__ == "__main__":
    os.umask(0o077)
    if sys.argv[1:] == ["capture"]:
        capture()
    elif sys.argv[1:] == ["once"]:
        run()
    elif sys.argv[1:] == ["watch"]:
        watch()
    else:
        sys.exit("Use once or watch")
