import asyncio
import hashlib
import json
import os
import re
import tempfile
from pathlib import Path
from aiohttp import WSMsgType, web
import p2p_probe

ROOT = Path(__file__).resolve().parent
APP = ROOT.parent / "MinecraftConnect.exe"


async def game(request):
    if "voice" in request.query:
        raise web.HTTPGone()
    if request.query.get("probe") == "ui":
        return web.FileResponse(ROOT / "p2p.html", headers={"Cache-Control": "no-store", "Referrer-Policy": "no-referrer", "X-Frame-Options": "DENY"})
    socket = web.WebSocketResponse(max_msg_size=256 * 1024, compress=False)
    if not socket.can_prepare(request).ok:
        return web.FileResponse(ROOT / "mc.html", headers={"Cache-Control": "no-cache"})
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
    if "voice" in request.query:
        raise web.HTTPGone()
    if request.query.get("probe") != "tail-bind":
        return await p2p_probe.signal(request)
    auth = re.fullmatch(r"Bearer ([0-9a-f]{64})", request.headers.get("Authorization", ""))
    if not auth or not p2p_probe.active(hashlib.sha256(auth[1].encode("ascii")).hexdigest(), "ExampleOwner"):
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
    app.router.add_post("/mc", control)
    app.router.add_get("/mc", game)
    app.router.add_get("/mc/", game)
    app.router.add_get("/mc/download", download)
    web.run_app(app, host="127.0.0.1", port=25567, access_log=None)
