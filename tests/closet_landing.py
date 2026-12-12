"""Check the K shortcut and /mc anchors in Chrome with local, synthetic sessions."""
import http.server
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import tempfile
import threading
import time
from urllib.parse import parse_qs, urlsplit
import urllib.request

from websockets.sync.client import connect


SRC = Path(__file__).resolve().parents[1]
CHROME = shutil.which('chrome') or r'C:\Program Files\Google\Chrome\Application\chrome.exe'
PLAYER = dict(name='SampleBuilder', face='', online=False, position=None)
ASSETS = {
    ('closet', 'style'): 'closet.css', ('closet', 'script'): 'closet.js',
    ('hub', 'css'): 'community.css', ('hub', 'js'): 'community.js',
}


class Fixture(http.server.BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def send(self, data, status=200, mime='application/json'):
        if not isinstance(data, bytes):
            data = json.dumps(data).encode()
        self.send_response(status)
        self.send_header('Content-Type', mime + '; charset=utf-8')
        self.send_header('Content-Length', str(len(data)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Content-Security-Policy', "default-src 'self' 'unsafe-inline' data:")
        self.end_headers()
        self.wfile.write(data)

    def do_POST(self):
        case = self.server.case
        if self.path != '/mc?closet=redeem':
            return self.send({}, 404)
        case['count'] += 1
        body = self.rfile.read(int(self.headers['Content-Length']))
        time.sleep(.12)  # A fresh page's first anonymous state request finishes first.
        if case['expired'] or body != case['ticket'].encode() or case['count'] != 1:
            return self.send({}, 401)
        case['authenticated'] = True
        self.send(dict(name=PLAYER['name']))

    def do_GET(self):
        case = self.server.case
        url = urlsplit(self.path)
        query = parse_qs(url.query)
        if url.path != '/mc':
            return self.send({}, 404)
        if not query:
            return self.send((SRC / 'mc.html').read_bytes(), mime='text/html')
        for (key, value), name in ASSETS.items():
            if query.get(key) == [value]:
                mime = 'text/css' if name.endswith('.css') else 'text/javascript'
                return self.send((SRC / name).read_bytes(), mime=mime)
        if query.get('closet') == ['online']:
            time.sleep(case['roster'])
            return self.send(dict(limit=20, players=[dict(PLAYER, name='Sample' + str(i))
                                                    for i in range(6)]))
        if not case['authenticated']:
            return self.send({}, 401)
        if query.get('closet') == ['list']:
            time.sleep(case['wardrobe'])
            return self.send(dict(name=PLAYER['name'], items=[]))
        if query.get('hub') == ['state']:
            time.sleep(case['manual'])
            return self.send(dict(me=PLAYER['name'], admin=False, players=[PLAYER],
                                  board=dict(pins=[], share=[], notices=[], photos=[]),
                                  atlas=dict(tiles=[], at=int(time.time()))))
        self.send({}, 404)


def wait(check, timeout=10):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if check():
            return
        time.sleep(.05)
    raise AssertionError('Timed out waiting for the page')


class Browser:
    def __init__(self, socket):
        self.socket = socket
        self.seq = 0
        self.errors = []
        self.call('Page.enable')
        self.call('Runtime.enable')

    def call(self, method, **params):
        self.seq += 1
        self.socket.send(json.dumps(dict(id=self.seq, method=method, params=params)))
        while True:
            result = json.loads(self.socket.recv(timeout=12))
            if result.get('method') == 'Runtime.exceptionThrown':
                self.errors.append(result['params']['exceptionDetails']['text'])
            if result.get('id') == self.seq:
                assert 'error' not in result, method
                return result['result']

    def js(self, expression):
        result = self.call('Runtime.evaluate', expression=expression, returnByValue=True)
        assert 'exceptionDetails' not in result, expression
        return result['result'].get('value')

    def test(self, server, label, width, height, anchor='K', *, manual=.2, wardrobe=.02,
             roster=.02, expired=False, leave=False, existing=False):
        self.call('Page.navigate', url='about:blank')
        wait(lambda: self.js("location.href==='about:blank'"))
        case = server.case = dict(ticket=secrets.token_hex(32), count=0, expired=expired,
                                  manual=manual, wardrobe=wardrobe, roster=roster,
                                  authenticated=existing or anchor != 'K')
        self.call('Emulation.setDeviceMetricsOverride', width=width, height=height,
                  deviceScaleFactor=1, mobile=width < 600, screenWidth=width, screenHeight=height)
        fragment = 'closet=' + case['ticket'] if anchor == 'K' else anchor
        self.call('Page.navigate', url=f'http://127.0.0.1:{server.server_port}/mc#{fragment}')
        wait(lambda: self.js("document.readyState==='complete' && !!document.querySelector('.closet-head')"))
        assert self.js("!location.href.includes('closet=')"), 'Ticket remains in the address bar'
        if leave:
            # Real input during the slow request must override the original navigation.
            time.sleep(.4)
            self.call('Input.dispatchMouseEvent', type='mouseWheel', x=1, y=1, deltaX=0, deltaY=-3000)
            self.call('Input.dispatchKeyEvent', type='keyDown', key='Home', code='Home', windowsVirtualKeyCode=36)
            self.call('Input.dispatchKeyEvent', type='keyUp', key='Home', code='Home', windowsVirtualKeyCode=36)
            wait(lambda: self.js('scrollY<3'), 1.5)
        if expired:
            wait(lambda: self.js("document.querySelector('#closet-notice').innerText.length>0"))
            assert self.js("document.querySelector('#closet-panel').hidden && !document.querySelector('#closet-login').hidden")
        else:
            wait(lambda: self.js("!!document.querySelector('.h-map') && !document.querySelector('#closet-panel').hidden"))
        wait(lambda: self.js("document.querySelectorAll('.player').length===6"))
        time.sleep(.85)
        point = self.js("""(() => {
            const y = selector => Math.round(document.querySelector(selector).getBoundingClientRect().top);
            return {hub:y('#hub'), roster:y('#community'), heading:y('.closet-head'), scroll:scrollY};
        })()""")
        print(label, width, height, point, flush=True)
        assert case['count'] == int(anchor == 'K'), 'Ticket redemption count'
        assert not self.errors, self.errors
        if leave:
            assert point['scroll'] < 3, 'Late response moved the user away from the top'
        elif anchor == 'hub':
            assert 0 <= point['hub'] <= 28, 'Handbook anchor missed'
        elif anchor == 'community':
            assert 0 <= point['roster'] <= 30, 'Community anchor missed'
        elif expired:
            assert self.js("""(() => {
                const y = document.querySelector('#closet-notice').getBoundingClientRect().top;
                return y >= 0 && y < innerHeight;
            })()""")
            assert 0 <= point['heading'] < height / 2, 'Expired ticket prompt missed'
        else:
            assert abs(point['heading'] - 12) <= 6, 'K did not land at the wardrobe heading'


def main():
    with http.server.ThreadingHTTPServer(('127.0.0.1', 0), Fixture) as srv, \
            tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        chrome = subprocess.Popen([CHROME, '--headless=new', '--no-first-run', '--disable-extensions',
                                   '--disable-background-networking', '--disable-component-update',
                                   '--remote-debugging-port=0', '--user-data-dir=' + folder, 'about:blank'],
                                  creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0,
                                  stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            file = Path(folder) / 'DevToolsActivePort'
            wait(file.is_file)
            port = file.read_text().splitlines()[0]
            opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
            with opener.open(f'http://127.0.0.1:{port}/json/list', timeout=8) as response:
                page = next(p for p in json.load(response) if p['type'] == 'page')
            with connect(page['webSocketDebuggerUrl'], proxy=None) as socket:
                check = Browser(socket).test
                check(srv, 'Delayed handbook', 1366, 920, manual=.7)
                check(srv, 'Delayed wardrobe, existing session', 390, 844, manual=.03,
                      wardrobe=.45, roster=1.2, existing=True)
                check(srv, 'Very slow handbook', 320, 700, manual=5.3)
                check(srv, 'User scrolled away', 1366, 920, manual=2.4, leave=True)
                check(srv, 'Expired ticket', 390, 844, expired=True)
                check(srv, 'Handbook link', 1366, 920, 'hub')
                check(srv, 'Community link', 390, 844, 'community', manual=.8)
        finally:
            if chrome.poll() is None:
                chrome.terminate()
            chrome.wait(timeout=8)
            srv.shutdown()


if __name__ == '__main__':
    main()
