"""Integration tests. Starts its own servers on temporary loopback ports only."""
import argparse
import contextlib
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.error import HTTPError, URLError
from urllib.request import build_opener, ProxyHandler, Request

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / 'apps/backend/bin/Release/net10.0/Platform.dll'
http = build_opener(ProxyHandler({}))


def ports(count):
    with contextlib.ExitStack() as stack:
        sockets = [stack.enter_context(socket.socket()) for _ in range(count)]
        for sock in sockets:
            sock.bind(('127.0.0.1', 0))
        return [f'http://127.0.0.1:{sock.getsockname()[1]}' for sock in sockets]


def wait_for(check, seconds=12):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        try:
            if check():
                return
        except (URLError, FileNotFoundError, ConnectionError):
            pass
        time.sleep(.1)
    raise AssertionError(f'Timed out: {check}')


@contextlib.contextmanager
def child(args, cwd, **env):
    proc = subprocess.Popen(args, cwd=cwd, env={**os.environ, **env},
                            stdout=subprocess.DEVNULL)
    try:
        yield proc
    finally:
        if proc.poll() is None:
            proc.terminate()
        try:
            proc.wait(5)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()


class Fake(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        server = self.server
        server.paths.append(self.path)
        code, payload, delay = server.reply
        time.sleep(delay)
        self.send_response(code)
        self.send_header('Content-Type', 'application/json')
        if code == 302:
            self.send_header('Location', '/unexpected')
        self.end_headers()
        try:
            self.wfile.write(json.dumps(payload).encode())
        except (BrokenPipeError, ConnectionResetError):
            pass


def run(temp, rag_dir, hermes_dir):
    api, rag, ao = ports(3)
    port = lambda url: url.rsplit(':', 1)[1]
    settings = dict(Platform__Port=port(api), Platform__RagOrigin=rag,
                    Platform__HermesOrigin=ao, Platform__DataDir=str(temp/'state'),
                    Platform__IntervalSeconds='2', Platform__TimeoutSeconds='1')
    def backend():
        return child(['dotnet', str(DLL)], temp, **settings)

    def read(path='services', status=200, auth=True, project='local', method='GET'):
        headers = {}
        if auth:
            token = (temp/'state/viewer.key').read_text().strip()
            headers['Authorization'] = 'Bearer ' + token
        suffix = '' if path == 'session' else '?project_id='+project
        req = Request(api+'/ai/api/v1/'+path+suffix, headers=headers, method=method)
        try:
            res = http.open(req, timeout=3)
        except HTTPError as e:
            res = e
        with res:
            assert res.status == status, (path, res.status, status)
            if status == 200:
                assert res.headers['Cache-Control'] == 'no-store'
                return json.load(res)

    def state(name):
        return read('services/'+name)['service']

    def connected():
        return state('rag')['status'] == 'reachable' and state('hermes')['status'] == 'ready'

    with contextlib.ExitStack() as stack:
        if rag_dir:
            def start_rag():
                return child([sys.executable, '-m', 'app.api', '--port', port(rag)], rag_dir)
            workspace = temp/'workspace'
            workspace.mkdir()
            def start_ao(index):
                return child([sys.executable, '-m', 'hermes_equipment_poc.web_cli',
                              '--workspace-id', 'test', '--port', port(ao),
                              '--workspace-root', str(workspace), '--state-db', str(temp/f'ao{index}.db'),
                              '--equipment-rag-base-url', rag,
                              '--context-manager-base-url', 'http://127.0.0.1:8999'],
                             hermes_dir, PYTHONPATH=str(hermes_dir/'src'))
            rag_process = stack.enter_context(start_rag())
            ao_process = stack.enter_context(start_ao(1))
        else:
            def fake(origin, payload):
                server = stack.enter_context(ThreadingHTTPServer(('127.0.0.1', int(port(origin))), Fake))
                server.paths = []
                server.reply = (200, payload, 0)
                threading.Thread(target=server.serve_forever, daemon=True).start()
                stack.callback(server.shutdown)
                return server
            rag_stub = fake(rag, dict(status='ok', service='EquipmentRAG',
                                      api_version='v1', release_version='1.2.3', equipment='PRIVATE'))
            good = dict(status='ok', mode='local-single-user', worker_alive=True)
            ao_stub = fake(ao, good)

        with backend():
            wait_for(connected)
            assert read('session')['mode'] == 'live'
            assert len(read('work')['items']) == 2
            assert state('rag')['ready'] == 'unsupported'
            assert not state('hermes')['restart_allowed']
            assert 'equipment' not in state('rag')
            assert 'PRIVATE' not in json.dumps(read())
            print('Health:', state('rag')['version'],state('rag')['status'],state('hermes')['status'])
            read(auth=False, status=401)
            read(project='other', status=404)
            read('services/unknown', 404)
            read('services/rag/logs', 403)
            read('restarts', 404, method='POST')
            if rag_dir:
                for name, process in [('rag',rag_process), ('hermes',ao_process)]:
                    process.terminate()
                    process.wait(5)
                    wait_for(lambda: state(name)['status']=='unreachable')
                    last_ok = state(name)['last_ok_at']
                    assert last_ok
                    if name == 'rag':
                        assert state('hermes')['status'] == 'ready'
                        stack.enter_context(start_rag())
                    else:
                        assert state('rag')['status'] == 'reachable'
                        stack.enter_context(start_ao(2))
                    wait_for(connected)
                    assert state(name)['last_ok_at'] > last_ok
                    assert any(e['code']=='CONNECTION_ERROR' for e in read('services/'+name)['events'])
                    print(name, 'outage, isolation and recovery OK')
            else:
                previous = state('hermes')['last_ok_at']
                for reply, reason in [
                    ((200,dict(good, worker_alive=False),0),'WORKER_STOPPED'),
                    ((200,dict(good, worker_alive='false'),0),'INVALID_PAYLOAD'),
                    ((200,dict(good, mode='other'),0),'MODE_MISMATCH'),
                    ((403,{},0),'ACCESS_DENIED'), ((302,{},0),'HTTP_ERROR'),
                    ((200,good,1.4),'TIMEOUT')]:
                    ao_stub.reply = reply
                    wait_for(lambda: state('hermes')['reason'] == reason)
                    assert state('hermes')['last_ok_at'] == previous
                    assert state('rag')['status']=='reachable'
                rag_stub.reply = (200,dict(status='ok',service='other'),0)
                ao_stub.reply = (200,good,0)
                wait_for(lambda: state('rag')['reason']=='API_MISMATCH' and state('hermes')['status']=='ready')
                assert set(ao_stub.paths+rag_stub.paths) == {'/health'}
                print('Malformed payloads, worker down, wrong mode, denial, redirect and timeout OK')
            history = read('services/hermes')['events']
            assert len(history) >= 3
        with backend():
            wait_for(lambda: state('hermes')['status']=='ready')
            assert all(e in read('services/hermes')['events'] for e in history)
            print('Auth, project scope, read-only routes and SQLite retention OK')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--rag',type=Path)
    parser.add_argument('--hermes',type=Path)
    args = parser.parse_args()
    if bool(args.rag) != bool(args.hermes):
        parser.error('Pass both upstream roots or neither')
    with tempfile.TemporaryDirectory() as folder:
        run(Path(folder),args.rag and args.rag.resolve(),args.hermes and args.hermes.resolve())
