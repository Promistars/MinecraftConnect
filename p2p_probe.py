import asyncio
import hashlib
import ipaddress
import json
import re
import secrets
import sqlite3
import sys
import time
import uuid
from contextlib import closing
from pathlib import Path

from aiohttp import web

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / "rtc-libs"))
sys.path.insert(0, str(ROOT / "rtc-compat"))
from aiortc import RTCConfiguration, RTCIceServer, RTCPeerConnection, RTCSessionDescription

tickets = {}
sessions = set()
headers = {"Cache-Control": "no-store"}


def active(digest, required_name=None):
    with closing(sqlite3.connect((ROOT.parent / "invites.sqlite3").as_uri() + "?mode=ro", uri=True)) as db:
        row = db.execute("SELECT name FROM invites WHERE token=? AND active=1", (digest,)).fetchone()
    if not row or (required_name is not None and row[0] != required_name):
        return False
    name = row[0]
    player_id = str(uuid.UUID(bytes=hashlib.md5(("OfflinePlayer:" + name).encode()).digest(), version=3))
    return any(p["name"] == name and p["uuid"] == player_id
               for p in json.loads((ROOT.parent / "whitelist.json").read_text()))


def public_offer(sdp):
    lines = sdp.splitlines()
    media = [line for line in lines if line.startswith("m=")]
    if len(media) != 1 or not media[0].startswith("m=application "):
        raise ValueError()
    clean = []
    for line in lines:
        if line.startswith("a=candidate:"):
            fields = line.split()
            if len(fields) < 8 or fields[2].lower() != "udp" or fields[7] not in ("host", "srflx", "prflx"):
                continue
            try:
                addr = ipaddress.ip_address(fields[4])
            except ValueError:
                continue
            if not addr.is_global or addr.is_multicast:
                continue
        elif line.startswith("a=remote-candidates:"):
            continue
        clean.append(line)
    return "\r\n".join(clean) + "\r\n"


async def signal(request):
    mode = request.query.get("probe")
    auth = re.fullmatch(r"Bearer ([0-9a-f]{64})", request.headers.get("Authorization", ""))
    if not auth:
        raise web.HTTPUnauthorized()
    key = auth[1]
    now = time.monotonic()
    if mode == "ticket":
        digest = hashlib.sha256(key.encode("ascii")).hexdigest()
        if not active(digest):
            raise web.HTTPForbidden()
        for token, (owner, expiry) in list(tickets.items()):
            if owner == digest or expiry <= now:
                del tickets[token]
        token = secrets.token_hex(32)
        tickets[token] = (digest, now + 90)
        return web.Response(text=token, headers=headers)
    if mode != "offer":
        raise web.HTTPNotFound()
    digest, expiry = tickets.pop(key, (None, 0))
    if expiry <= now or not active(digest):
        raise web.HTTPForbidden()
    sdp = await request.text()
    if digest in sessions or len(sessions) >= 12:
        raise web.HTTPTooManyRequests()
    if len(sdp) > 32768:
        raise web.HTTPBadRequest()
    pc = RTCPeerConnection(RTCConfiguration(iceServers=[RTCIceServer("stun:stun.cloudflare.com:3478")]))
    sessions.add(digest)

    async def finish():
        await pc.close()
        sessions.discard(digest)

    @pc.on("datachannel")
    def on_channel(channel):
        count = 0
        @channel.on("message")
        def on_message(data):
            nonlocal count
            if channel.label == "latency" and count < 20 and isinstance(data, str) and re.fullmatch("[0-9a-f]{32}", data):
                count += 1
                channel.send(data)

    try:
        await pc.setRemoteDescription(RTCSessionDescription(sdp=public_offer(sdp), type="offer"))
        await asyncio.wait_for(pc.setLocalDescription(await pc.createAnswer()), 12)
    except BaseException as error:
        await finish()
        if isinstance(error, Exception):
            raise web.HTTPBadRequest(text="无法完成直连协商") from error
        raise
    asyncio.get_running_loop().call_later(45, lambda: asyncio.create_task(finish()))
    return web.Response(text=pc.localDescription.sdp, headers=headers)
