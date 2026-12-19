"""Phase 1B. Real lab processes, loopback only. Never controls installed services."""
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import tempfile
import uuid
from urllib.error import HTTPError
from urllib.request import Request

from backend import DLL, child, http, ports, wait_for


def run(root):
    origin, rag, hermes = ports(3)
    settings = dict(Platform__DataDir=str(root), Platform__RecoveryDriver='lab',
                    Platform__Port=origin.split(':')[-1], Platform__RagOrigin=rag,
                    Platform__HermesOrigin=hermes)
    exe = ['dotnet', str(DLL)]

    def issue(role):
        return subprocess.check_output(exe+['--issue', role], cwd=root,
                                       env={**os.environ, **settings}, text=True).strip()

    op, ap = issue('operator'), issue('approver')
    csrf = {}

    def call(role, endpoint='restarts', data=None, status=200, key=None, **headers):
        url = origin+'/ai/api/v1/'+endpoint
        if endpoint != 'session':
            url += ('&' if '?' in url else '?')+'project_id=local'
        h = {'Authorization': 'Bearer '+role, 'Origin': origin,
             'Content-Type': 'application/json', 'X-CSRF-Token': csrf.get(role, '-'),
             'Idempotency-Key': key or uuid.uuid4().hex}
        payload = json.dumps(data).encode() if data else None
        try:
            res = http.open(Request(url, payload, {**h, **headers}), timeout=6)
        except HTTPError as err:
            res = err
        with res:
            if isinstance(status, tuple):
                assert res.code in status
                return res.code
            assert res.code == status, (endpoint, res.code, status)
            return json.load(res)

    def sql(query):
        with sqlite3.connect(root/'recovery.db') as db:
            db.execute(query)

    def command(action='start'):
        return dict(service_id='test-worker', action=action,
                    state_revision=call(op)['state_revision'], reason='현장 점검')

    def submit(action='start'):
        return call(op, data=command(action), status=202)['request_id']

    def decide(rid, vote='approve', status=202, actor=None):
        return call(actor or ap, 'restarts/'+rid+'/decision',
                    dict(decision=vote, reason='영향 확인'), status)

    def expect(rid, state):
        wait_for(lambda: call(ap, 'restarts/'+rid)['status'] == state)

    def pulse():
        return json.loads((root/'worker'/'worker.json').read_text())

    # An executor restart invalidates even a previously eligible pending request.
    with child(exe, root, **settings), child(exe+['--executor'], root, **settings):
        wait_for(lambda: call(op)['allowed'] == ['start'])
        csrf[op] = call(op, 'session')['csrf_token']
        pending = submit()

    with child(exe, root, **settings), child(exe+['--executor'], root, **settings) as runner:
        expect(pending, 'invalidated')
        wait_for(lambda: call(op)['allowed'] == ['start'])
        viewer = (root/'viewer.key').read_text().strip()
        for token in (op, ap):
            csrf[token] = call(token, 'session')['csrf_token']
        call(viewer, status=403)
        call(op, 'audit', status=403)
        body = command()
        call(viewer, data=body, status=403)
        call(op, data=body, status=403, Origin='http://invalid.test')
        call(op, data=body, status=403, **{'X-CSRF-Token': 'bad'})
        call(op, data=dict(body, service_id='hermes'), status=422)
        call(op, data=dict(body, command='x'), status=422)
        call(op, data=dict(body, action='restart'), status=409)
        sql("CREATE TRIGGER fault BEFORE INSERT ON audit BEGIN SELECT RAISE(ABORT,'fault'); END")
        call(op, data=body, status=503)
        sql('DROP TRIGGER fault')
        assert len(call(op)['items']) == 1
        rid = call(op, data=body, key='repeat', status=202)['request_id']
        assert call(op, data=body, key='repeat', status=202)['request_id'] == rid
        call(op, data=dict(body, reason='다름'), key='repeat', status=409)
        call(op, data=body, status=409)
        decide(rid, actor=op, status=403)
        decide(rid, 'reject')
        expect(rid, 'rejected')
        rid = submit()
        sql("""UPDATE tickets SET data=json_set(data,'$.ExpiresAt','2000-01-01T00:00:00Z') WHERE active=1""")
        decide(rid, status=409)
        expect(rid, 'expired')
        rid = submit()
        op2 = issue('operator')
        call(op, status=401)
        op = op2
        csrf[op] = call(op, 'session')['csrf_token']
        expect(rid, 'invalidated')
        rid = submit()
        sql("""UPDATE tickets SET data=json_set(data,'$.ConfigVersion','lab:0') WHERE active=1""")
        expect(rid, 'invalidated')
        assert not (root/'worker'/'worker.json').exists()
        print('PASS policy, audit rollback, idempotency, rejection, expiry and revocation')

        rid = submit()
        with ThreadPoolExecutor(2) as pool:
            votes = [pool.submit(decide, rid, status=(202,409)) for _ in range(2)]
            assert sorted(job.result() for job in votes) == [202,409]
        expect(rid, 'succeeded')
        assert call(op)['allowed'] == []
        call(op, data=command('restart'), status=409)
        old = pulse()
        fault = root/'worker'/(old['Instance']+'.fault')
        busy = root/'worker'/(old['Instance']+'.busy')
        busy.touch()
        fault.touch()
        wait_for(lambda: call(op)['state'] == 'not_ready' and not call(op)['idle'])
        call(op, data=command('restart'), status=409)
        busy.unlink()
        wait_for(lambda: call(op)['allowed'] == ['restart'])
        rid = submit('restart')
        fault.unlink()
        expect(rid, 'invalidated')
        fault.touch()
        wait_for(lambda: call(op)['allowed'] == ['restart'])
        rid = submit('restart')
        decide(rid)
        expect(rid, 'succeeded')
        new = pulse()
        assert new['Instance'] != old['Instance'] and new['ProcessId'] != old['ProcessId']
        events = call(ap, 'audit?request_id='+rid)['items']
        assert [e['action'] for e in events] == ['succeeded','verifying','executing','approved','pending']
        cursor = call(ap, 'audit?limit=1')['next_cursor']
        assert call(ap, 'audit?cursor='+cursor)['items'][0] == events[1]
        print('PASS concurrent approvals, start, busy/healthy guards, recovery, restart, audit')

        if os.getenv('TEST_VERIFY_TIMEOUT') == '1':
            (root/'worker'/(new['Instance']+'.fault')).touch()
            wait_for(lambda: call(op)['allowed'] == ['restart'])
            rid = submit('restart')
            decide(rid)
            wait_for(lambda: pulse()['Instance'] != new['Instance'])
            new = pulse()
            (root/'worker'/(new['Instance']+'.fault')).touch()
            wait_for(lambda: call(ap, 'restarts/'+rid)['status'] == 'failed', 100)
            assert pulse()['Instance'] == new['Instance']
            print('PASS 90-second readiness timeout without automatic restart')

        (root/'worker'/(new['Instance']+'.fault')).touch()
        wait_for(lambda: call(op)['allowed'] == ['restart'])
        rid = submit('restart')
        decide(rid)
        expect(rid, 'verifying')
        runner.kill()
        runner.wait()
        with child(exe+['--executor'], root, **settings):
            expect(rid, 'indeterminate')
            wait_for(lambda: call(ap)['state'] == 'stopped')
            call(op, data=command(), status=409)
            print('PASS interrupted execution locked without replay')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as temp:
        run(Path(temp))
