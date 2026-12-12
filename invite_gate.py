"""Run from the Minecraft server directory as the game service account."""
import asyncio
import base64
import contextlib
import hashlib
import json
import os
import re
import secrets
import sqlite3
import sys
import tempfile
import time
import uuid
from pathlib import Path

FRONT = 25565
BACK = 25566
NAME = re.compile(r"[A-Za-z0-9_]{3,16}\Z")
TOKEN = re.compile(r"[0-9a-f]{64}\Z")
DB = Path("invites.sqlite3")
sessions = {}


def digest(value):
    return hashlib.sha256(value.encode("ascii")).hexdigest()


def offline_id(name):
    bits = hashlib.md5(("OfflinePlayer:" + name).encode()).digest()
    return str(uuid.UUID(bytes=bits, version=3))


def records(file):
    return json.loads(Path(file).read_text())


def in_list(name):
    return any(p["name"] == name and p["uuid"] == offline_id(name)
               for p in records("whitelist.json"))


def console(command):
    fd = os.open("paper-console.fifo", os.O_WRONLY | os.O_NONBLOCK)
    with os.fdopen(fd, "w") as pipe:
        pipe.write(command + "\n")


def reserve(db, code, name, token):
    with db:
        db.execute("BEGIN IMMEDIATE")
        entry = db.execute("SELECT name,token FROM invites WHERE code=?", (digest(code),)).fetchone()
        if entry is None:
            return False
        if entry[0] is not None:
            return entry == (name, digest(token))
        if any(p.get("name","").casefold() == name.casefold()
               for file in ("ops.json", "whitelist.json", "usercache.json", "banned-players.json")
               for p in records(file)):
            return False
        try:
            db.execute("UPDATE invites SET name=?,token=? WHERE code=?", (name,digest(token),digest(code)))
        except sqlite3.IntegrityError:
            return False
    return True


async def claim(db, code, name, token):
    # An active friend's original invitation doubles as a recovery secret.
    # Keep operator accounts on the existing, time-limited MOVE flow.
    row = db.execute("SELECT name,token FROM invites WHERE code=? AND active=1",
                     (digest(code),)).fetchone()
    if row:
        if row[0] != name or not in_list(name):
            return False
        new_key = digest(token)
        if row[1] == new_key:
            return True
        if any(p["uuid"] == offline_id(name) or p["name"].casefold() == name.casefold()
               for p in records("ops.json")):
            return False
        with db:
            try:
                changed = db.execute("UPDATE invites SET token=? WHERE code=? AND token=? AND active=1",
                                     (new_key, digest(code), row[1])).rowcount
            except sqlite3.IntegrityError:
                return False
            if not changed:
                return False
            db.execute("DELETE FROM transport_keys WHERE token=?", (row[1],))
            db.execute("DELETE FROM transfers WHERE name=?", (name,))
        for task in tuple(sessions.get(row[1], ())):
            task.cancel()
        return True
    if not reserve(db, code, name, token):
        return False
    if not in_list(name):
        # Vanilla's name lookup can lowercase offline profiles. Preserve the
        # exact login name and UUID that the gateway verified at registration.
        players = records("whitelist.json")
        if any(p["name"].casefold() == name.casefold() for p in players):
            return False
        players.append({"uuid": offline_id(name), "name": name})
        with tempfile.NamedTemporaryFile(mode="w", dir=".", delete=False) as out:
            json.dump(players, out, indent=2)
            out.flush()
            os.fsync(out.fileno())
        os.replace(out.name, "whitelist.json")
    with Path("fabric-console.log").open("rb") as log:
        log.seek(0, os.SEEK_END)
        console("whitelist reload")
        for _ in range(60):
            await asyncio.sleep(0.15)
            if b"System chat: Reloaded the whitelist" in log.read():
                break
        else:
            raise RuntimeError("whitelist reload pending")
    if not in_list(name):
        raise RuntimeError("whitelist update pending")
    with db:
        db.execute("UPDATE invites SET active=1 WHERE token=?", (digest(token),))
    return True


def transfer(db, code, name, token):
    """The Windows client has already saved the new key before this request."""
    new_key = digest(token)
    with db:
        db.execute("BEGIN IMMEDIATE")
        record = db.execute("SELECT name, old_key, used, expires FROM transfers WHERE code=?",
                            (digest(code),)).fetchone()
        if not record or record[0] != name or not in_list(name):
            return False
        current = db.execute("SELECT token FROM invites WHERE name=? AND active=1", (name,)).fetchone()
        if record[2]:
            # A lost acknowledgement is recoverable only with the key now on file.
            return current == (new_key,)
        if record[3] <= time.time() or current != (record[1],) or new_key == record[1]:
            return False
        try:
            db.execute("UPDATE invites SET token=? WHERE token=?", (new_key, record[1]))
        except sqlite3.IntegrityError:
            return False
        db.execute("UPDATE transfers SET used=1 WHERE code=?", (digest(code),))
    for task in tuple(sessions.get(record[1], ())):
        task.cancel()
    return True


def issue_transfer(db, name):
    code = "MOVE-" + secrets.token_urlsafe(24)
    with db:
        db.execute("BEGIN IMMEDIATE")
        row = db.execute("SELECT token FROM invites WHERE name=? COLLATE BINARY AND active=1", (name,)).fetchone()
        if not row or not in_list(name):
            sys.exit("No active registration with that exact name")
        db.execute("DELETE FROM transfers WHERE name=?", (name,))
        db.execute("INSERT INTO transfers(code,name,old_key,expires) VALUES(?,?,?,?)",
                   (digest(code), name, row[0], int(time.time()) + 86400))
    return code


async def framed(reader, maximum):
    length = 0
    prefix = bytearray()
    for i in range(3):
        b = (await reader.readexactly(1))[0]
        prefix.append(b)
        length |= (b & 127) << (7*i)
        if b < 128:
            break
    else:
        raise ValueError("length")
    if not 0 < length <= maximum:
        raise ValueError("length")
    payload = await reader.readexactly(length)
    return bytes(prefix) + payload, payload


def integer(data, pos):
    value = 0
    for i in range(5):
        b = data[pos]
        pos += 1
        value |= (b & 127) << (7*i)
        if b < 128:
            return value, pos
    raise ValueError("varint")


async def preface(reader, name):
    wire, data = await framed(reader, 2048)
    packet, pos = integer(data, 0)
    protocol, pos = integer(data, pos)
    length, pos = integer(data, pos)
    intent, end = integer(data, pos + length + 2)
    if packet != 0 or end != len(data) or intent not in (1, 2):
        raise ValueError("handshake")
    if intent == 1:
        # Status connections get only a status request and an optional ping.
        request, payload = await framed(reader, 1)
        if payload != b"\0":
            raise ValueError("status")
        return wire + request, True
    login, data = await framed(reader, 128)
    packet, pos = integer(data, 0)
    length, pos = integer(data, pos)
    if protocol != 778 or packet != 0 or data[pos:pos+length] != name.encode("ascii") or len(data) != pos+length+16:
        raise ValueError("login identity")
    return wire + login, False


async def pump(reader, writer):
    while chunk := await reader.read(65536):
        writer.write(chunk)
        await writer.drain()


async def handle(reader, writer, db):
    upstream = None
    session_key = None
    tasks = []
    try:
        line = await asyncio.wait_for(reader.readline(), 8)
        fields = line.decode("ascii").strip().split(" ")
        if len(fields) == 3 and fields[0] == "SSHKEY" and TOKEN.fullmatch(fields[1]):
            key = fields[2]
            raw = base64.b64decode(key, validate=True)
            valid = len(raw) == 51 and raw.startswith(b"\x00\x00\x00\x0bssh-ed25519\x00\x00\x00\x20")
            hashed = digest(fields[1])
            row = db.execute("SELECT name FROM invites WHERE token=? AND active=1", (hashed,)).fetchone()
            if valid and row and in_list(row[0]):
                with db:
                    db.execute("INSERT INTO transport_keys(token,pub) VALUES(?,?) ON CONFLICT(token) DO UPDATE SET pub=excluded.pub", (hashed,key))
                writer.write(b"OK\n")
            else:
                writer.write(b"DENIED\n")
            await writer.drain()
            return
        if len(fields) == 4 and fields[0] in ("CLAIM", "MOVE") and NAME.fullmatch(fields[2]) and TOKEN.fullmatch(fields[3]) and len(fields[1]) <= 96:
            ok = transfer(db, *fields[1:]) if fields[0] == "MOVE" else await claim(db, *fields[1:])
            writer.write(b"OK\n" if ok else b"DENIED\n")
            await writer.drain()
            return
        if len(fields) != 2 or fields[0] != "OPEN" or not TOKEN.fullmatch(fields[1]):
            return
        row = db.execute("SELECT name FROM invites WHERE token=? AND active=1", (digest(fields[1]),)).fetchone()
        if not row or not in_list(row[0]):
            writer.write(b"DENIED\n")
            await writer.drain()
            return
        session_key = digest(fields[1])
        sessions.setdefault(session_key, set()).add(asyncio.current_task())
        writer.write(b"OK\n")
        await writer.drain()
        first, status = await asyncio.wait_for(preface(reader, row[0]), 12)
        remote, upstream = await asyncio.open_connection("127.0.0.1", BACK)
        upstream.write(first)
        await upstream.drain()
        if status:
            reply, _ = await asyncio.wait_for(framed(remote, 2097151), 10)
            writer.write(reply)
            await writer.drain()
            ping, payload = await asyncio.wait_for(framed(reader, 9), 10)
            if len(payload) == 9 and payload[0] == 1:
                writer.write(ping)
                await writer.drain()
            return
        tasks = [asyncio.create_task(pump(reader, upstream)), asyncio.create_task(pump(remote, writer))]
        await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
    except (OSError, ValueError, IndexError, EOFError, asyncio.TimeoutError, RuntimeError) as exc:
        if isinstance(exc, RuntimeError):
            print(str(exc), flush=True)
    finally:
        if session_key is not None:
            active = sessions[session_key]
            active.discard(asyncio.current_task())
            if not active:
                del sessions[session_key]
        for task in tasks:
            task.cancel()
        if tasks:
            await asyncio.gather(*tasks, return_exceptions=True)
        for stream in (upstream, writer):
            if stream:
                stream.close()
                with contextlib.suppress(OSError):
                    await stream.wait_closed()


async def serve(db):
    server = await asyncio.start_server(lambda r,w: handle(r,w,db), "127.0.0.1", FRONT, limit=4096)
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    os.umask(0o077)
    db = sqlite3.connect(DB)
    db.execute("CREATE TABLE IF NOT EXISTS invites(code TEXT PRIMARY KEY,name TEXT COLLATE NOCASE UNIQUE,token TEXT UNIQUE,active INTEGER DEFAULT 0)")
    db.execute("CREATE TABLE IF NOT EXISTS transfers(code TEXT PRIMARY KEY,name TEXT UNIQUE,old_key TEXT NOT NULL,expires INTEGER NOT NULL,used INTEGER NOT NULL DEFAULT 0)")
    db.execute("CREATE TABLE IF NOT EXISTS transport_keys(token TEXT PRIMARY KEY,pub TEXT NOT NULL)")
    db.execute("CREATE INDEX IF NOT EXISTS transport_pub ON transport_keys(pub)")
    if sys.argv[1:] == ["serve"]:
        asyncio.run(serve(db))
    elif sys.argv[1:] == ["issue"]:
        code = secrets.token_urlsafe(18)
        with db:
            db.execute("INSERT INTO invites(code) VALUES (?)", (digest(code),))
        print(code)
    elif len(sys.argv) == 3 and sys.argv[1] == "transfer":
        print(issue_transfer(db, sys.argv[2]))
    else:
        sys.exit("Use serve, issue or transfer NAME")
