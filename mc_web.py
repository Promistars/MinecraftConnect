import asyncio
import base64
import hashlib
import json
import os
import re
import tempfile
from pathlib import Path
from aiohttp import WSMsgType, web
import p2p_probe
import closet
import community

ROOT = Path(__file__).resolve().parent
APP = ROOT.parent / "MinecraftConnect.exe"


async def game(request):
    if "hub" in request.query:
        return await community.handle(request)
    if "closet" in request.query:
        return await closet.wardrobe(request)
    if "voice" in request.query:
        raise web.HTTPGone()
    if request.query.get("probe") == "ui":
        return web.FileResponse(ROOT / "p2p.html", headers={"Cache-Control": "no-store", "Referrer-Policy": "no-referrer", "X-Frame-Options": "DENY"})
    socket = web.WebSocketResponse(max_msg_size=256 * 1024, compress=False)
    if not socket.can_prepare(request).ok:
        return web.FileResponse(ROOT / "mc.html", headers={
            "Cache-Control": "no-cache", "X-Frame-Options": "DENY",
            "Content-Security-Policy": "frame-ancestors 'none'", "Referrer-Policy": "no-referrer"})
    reader, writer = await asyncio.open_connection("127.0.0.1", 25565)
    jobs = []
    try:
        await socket.prepare(request)

        async def to_gate():
            async for message in socket:
                if message.type != WSMsgType.BINARY:
                    break
                writer.write(message.data)
                await writer.drain()

        async def to_player():
            while data := await reader.read(65536):
                await socket.send_bytes(data)

        jobs = [asyncio.create_task(to_gate()), asyncio.create_task(to_player())]
        await asyncio.wait(jobs, return_when=asyncio.FIRST_COMPLETED)
    finally:
        for job in jobs:
            job.cancel()
        await asyncio.gather(*jobs, return_exceptions=True)
        writer.close()
        await writer.wait_closed()
        await socket.close()
    return socket


async def download(request):
    if request.query.get("mode") in ("mods", "pack"):
        # One atomic release for the signed launcher feed and the manual download.
        try:
            data = (ROOT / "clientmods.manifest").read_bytes()
            tag, revision, encoded, identities, signature = data.strip().split(b"|")
            if tag != b"FriendsMC.ClientMods.1" or not revision.isdigit() or not identities or not signature:
                raise ValueError
            if request.query["mode"] == "pack":
                return web.Response(body=base64.b64decode(encoded, validate=True), headers={
                    "Content-Disposition": 'attachment; filename="FriendsMC-26.4-Xaero.mrpack"',
                    "Content-Type": "application/octet-stream", "Cache-Control": "no-store",
                    "X-Content-Type-Options": "nosniff",
                })
            return web.Response(body=data, headers={
                "Content-Type": "text/plain", "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff",
            })
        except FileNotFoundError:
            raise web.HTTPNotFound()
        except (OSError, ValueError):
            raise web.HTTPServiceUnavailable()
    if request.query.get("mode") == "release":
        if not (ROOT / "release.manifest").is_file():raise web.HTTPNotFound()
        return web.FileResponse(ROOT / "release.manifest", headers={
            "Content-Type":"text/plain", "Cache-Control":"no-store", "X-Content-Type-Options":"nosniff",
        })
    if request.query.get("mode") == "mefrp":
        return web.FileResponse(ROOT / "MinecraftMeTest.exe", headers={
            "Content-Disposition": 'attachment; filename="MinecraftMeTest.exe"',
            "Content-Type": "application/octet-stream", "Cache-Control": "no-store",
        })
    if request.query.get("mode") == "tailscale":
        return web.FileResponse(ROOT / "MinecraftTailTest.exe", headers={
            "Content-Disposition": 'attachment; filename="MinecraftTailTest.exe"',
            "Content-Type": "application/octet-stream", "Cache-Control": "no-store",
        })
    if request.query.get("mode") == "ssh":
        return web.FileResponse(ROOT / "MinecraftSSHTest.exe", headers={
            "Content-Disposition": 'attachment; filename="MinecraftSSHTest.exe"',
            "Content-Type": "application/octet-stream", "Cache-Control": "no-cache",
            "X-Content-Type-Options": "nosniff",
        })
    filename = "MinecraftP2PTest.exe" if request.query.get("mode") == "p2p" else "MinecraftConnect.exe"
    return web.FileResponse(APP, headers={
        "Content-Type": "application/octet-stream",
        "Content-Disposition": f'attachment; filename="{filename}"',
        "Cache-Control": "no-cache",
        "X-Content-Type-Options": "nosniff",
    })


async def control(request):
    if "hub" in request.query:
        return await community.handle(request)
    if "closet" in request.query:
        return await closet.wardrobe(request)
    if "voice" in request.query:
        raise web.HTTPGone()
    if request.query.get("probe") != "tail-bind":
        return await p2p_probe.signal(request)
    auth = re.fullmatch(r"Bearer ([0-9a-f]{64})", request.headers.get("Authorization", ""))
    if not auth or not community.OWNER or not p2p_probe.active(hashlib.sha256(auth[1].encode("ascii")).hexdigest(), community.OWNER):
        raise web.HTTPForbidden()
    node = await request.text()
    if not re.fullmatch(r"[!-~]{1,128}", node):
        raise web.HTTPBadRequest()
    folder = ROOT.parent / "mc-tailnet"
    status = folder / "status.json"
    if not status.is_file():
        raise web.HTTPServiceUnavailable()
    target = folder / "allowed-node"
    if not target.exists():
        with tempfile.NamedTemporaryFile(dir=folder, mode="w", delete=False) as tmp:
            tmp.write(node)
        try:
            os.link(tmp.name, target)
        except FileExistsError:
            pass
        finally:
            os.unlink(tmp.name)
    if target.read_text() != node:
        raise web.HTTPConflict()
    return web.json_response(json.loads(status.read_text()), headers={"Cache-Control": "no-store"})


if __name__ == "__main__":
    app = web.Application()
    app.router.add_get('/minecraft/profile/lookup/name/{key:[0-9a-f]{16}}', closet.signed.profile)
    app.router.add_get('/session/minecraft/profile/{key:[0-9a-f]{32}}', closet.signed.profile)
    app.router.add_post("/mc", control)
    app.router.add_get("/mc", game)
    app.router.add_get("/mc/", game)
    app.router.add_get("/mc/download", download)
    web.run_app(app, host="127.0.0.1", port=25567, access_log=None)
