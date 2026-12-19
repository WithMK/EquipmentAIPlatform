"""Real local servers in an isolated POSIX process group and temporary workspace."""
import json
import os
from pathlib import Path
import signal
import socket
import subprocess
import sys
import tempfile
import uuid
from urllib.error import HTTPError
from urllib.request import Request

from backend import DLL, child, http, ports, wait_for


def run(root, rag, hermes):
    origin, r, h = ports(3)
    workspace = root/'workspace'
    workspace.mkdir()
    env = dict(Platform__DataDir=str(root), Platform__RecoveryDriver='managed',
               Platform__ContextOrigin='http://127.0.0.1:8999', Platform__Port=origin.split(':')[-1], Platform__RagOrigin=r, Platform__HermesOrigin=h,
               Platform__RagRoot=str(rag), Platform__HermesRoot=str(hermes),
               Platform__WorkspaceRoot=str(workspace), Platform__HermesStateDb=str(root/'ao.db'),
               Platform__RagPython=sys.executable, Platform__HermesPython=sys.executable)
    exe = ['dotnet', str(DLL)]
    keys = {role: subprocess.check_output(exe+['--issue', role], env={**os.environ, **env},
                                         text=True).strip() for role in ('operator', 'approver')}
    csrf = {}

    def api(path, data=None, role='operator', expected=200):
        req = Request(origin+'/ai/api/v1/'+path+'?project_id=local',
                      json.dumps(data).encode() if data else None,
                      {'Authorization': 'Bearer '+keys[role], 'Content-Type': 'application/json',
                       'Origin': origin, 'X-CSRF-Token': csrf.get(role, '-'),
                       'Idempotency-Key': uuid.uuid4().hex})
        try:
            res = http.open(req, timeout=5)
        except HTTPError as err:
            res = err
        with res:
            assert res.code == expected, (path, res.code)
            return json.load(res)

    def check(name, url):
        base = 'managed/'+name+'/'
        board = base+'restarts'
        other = 'hermes' if name == 'rag' else 'rag'
        wait_for(lambda: api(board)['allowed'] == ['start'])
        old = None
        for action in ('start', 'restart'):
            body = dict(service_id=name, action=action, reason='점검', state_revision=api(board)['state_revision'])
            api(board, dict(body, service_id=other), expected=422)
            rid = api(board, body, expected=202)['request_id']
            decision = dict(decision='approve', reason='승인')
            route = 'restarts/'+rid+'/decision'
            api(base+route, decision, expected=403)
            api('managed/'+other+'/'+route, decision, 'approver', 404)
            api(base+route, decision, 'approver', 202)
            wait_for(lambda: api(board+'/'+rid)['status'] == 'succeeded', 22)
            with http.open(url+'/health', timeout=3) as res:
                data = json.load(res)
                assert data['worker_alive'] if name == 'hermes' else data['service'] == 'EquipmentRAG'
            pid = json.loads((root/name/'worker'/'worker.json').read_text())['ProcessId']
            assert pid != old
            old = pid
            assert api(base+'audit', role='approver')['items'][0]['service_id'] == name
            print('PASS', name, action, pid, flush=True)
            if action == 'start':
                with socket.create_connection(('127.0.0.1', int(url.split(':')[-1]))) as sock:
                    route = b'/v1/answer' if name == 'rag' else b'/v1/tasks'
                    sock.sendall(b'POST '+route+b' HTTP/1.0\r\nX-AO-Request: 1\r\nContent-Type: application/json\r\nContent-Length: 10\r\n\r\n')
                    wait_for(lambda: api(board)['state']=='ready' and not api(board)['idle'])
                    assert not api(board)['allowed']
                    sock.sendall(b'{}        ')
                    sock.recv(2048)
                wait_for(lambda: api(board)['allowed'] == ['restart'])

    with child(exe, root, **env):
        wait_for(lambda: api('session')['managed_services'] == ['rag', 'hermes'])
        for role in keys:
            csrf[role] = api('session', role=role)['csrf_token']
        proc = subprocess.Popen(exe+['--executor'], cwd=root, env={**os.environ, **env}, start_new_session=True)
        try:
            check('rag', r)
            check('hermes', h)
        finally:
            os.killpg(proc.pid, signal.SIGTERM)
            proc.wait(timeout=10)
            wait_for(lambda: not (root/'ao.db.web.db.worker.lock').exists())


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as temp:
        run(Path(temp), *(Path(path).resolve() for path in sys.argv[1:]))
