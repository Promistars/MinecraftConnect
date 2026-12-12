"""TLS-only loopback target for the managed TCP tunnel."""
import asyncio
import contextlib
import re
import ssl
from pathlib import Path


async def pump(source, target):
    while data := await source.read(65536):
        target.write(data)
        await target.drain()


async def handle(client, downstream):
    upstream = None
    tasks = []
    try:
        line = await asyncio.wait_for(client.readline(), 8)
        if not re.fullmatch(rb"OPEN [0-9a-f]{64}\n", line):
            return
        gate, upstream = await asyncio.open_connection("127.0.0.1", 25565)
        upstream.write(line)
        await upstream.drain()
        reply = await asyncio.wait_for(gate.readline(), 5)
        downstream.write(reply)
        await downstream.drain()
        if reply == b"OK\n":
            tasks = [asyncio.create_task(pump(client, upstream)),
                     asyncio.create_task(pump(gate, downstream))]
            await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
    except (OSError, ValueError, asyncio.TimeoutError):
        pass
    finally:
        for task in tasks:
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)
        for writer in (downstream, upstream):
            if writer:
                writer.close()
                with contextlib.suppress(OSError, asyncio.TimeoutError):
                    await asyncio.wait_for(writer.wait_closed(), 2)


async def main():
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2
    cert = Path.home() / "mc-tailnet"
    ctx.load_cert_chain(cert / "tls.crt", cert / "tls.key")
    server = await asyncio.start_server(handle, "127.0.0.1", 25568, ssl=ctx, ssl_handshake_timeout=6)
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    asyncio.run(main())
