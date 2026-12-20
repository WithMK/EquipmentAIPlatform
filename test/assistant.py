"""Original Hermes Web + local HTTP fixtures for ContextManager and EquipmentRAG."""
import json
import os
import secrets
import subprocess
import sys
import tempfile
import threading
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request
from backend import DLL, child, ports, wait_for, http


class Proxy(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        payload = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        if self.path == '/v1/scope':
            assert not payload and self.headers.get('Authorization') == 'Bearer '+self.server.rag_key
            body = dict(scope=self.server.scope)
        elif self.path == '/v1/retrieve':
            if hasattr(self.server, 'rag_key'):
                assert self.headers.get('Authorization') == 'Bearer '+self.server.rag_key
            self.server.queries.append(payload['query'])
            body = dict(sources=[dict(source_id='S1', source_type='document', record_id='doc1',
                                      file_name='Loader 점검표.pdf', text='E-024 진공 센서 점검 이력')])
            if hasattr(self.server, 'scope'):
                body.update(query=payload['query'], scope=self.server.scope)
                body['sources'][0].update(equipment='demo', project='training', revision='V1',
                    document_status='active', is_latest=True,
                    text='E-024 진공 센서 점검 이력\n진공 센서 점검 이력을 확인하세요.')
        else:
            assert self.path == '/v1/chat/completions'
            assert self.headers.get('Authorization') == 'Bearer '+self.server.token
            assert payload['model'] == 'local-chat'
            self.server.prompts.append(payload)
            if self.server.fail:
                self.send_error(503)
                return
            prompt = payload['messages'][-1]['content']
            grounded = 'E-024' in prompt
            if grounded:
                answer = ('진공 센서 점검 이력을 확인하세요. [S1]' if 'Client conversation' not in prompt
                          else '앞서 말씀하신 E-024 관련 기록은 진공 센서 점검 이력입니다. [S1]')
            else:
                answer = '안녕하세요.'
            if getattr(self.server, 'wrong_text', False):
                answer = '관련 없는 값은 900ms입니다. [S1]'
            body = dict(choices=[dict(message=dict(content=answer), finish_reason='stop')])
        out = json.dumps(body).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(out)))
        self.end_headers()
        self.wfile.write(out)


def run(root, hermes, browser=None):
    origin, ao = ports(2)
    base = origin+'/ai/api/v1/'
    proxy = ThreadingHTTPServer(('127.0.0.1', 0), Proxy)
    proxy.prompts, proxy.queries, proxy.fail, proxy.token = [], [], False, secrets.token_hex(24)
    target = 'http://127.0.0.1:'+str(proxy.server_port)
    threading.Thread(target=proxy.serve_forever, daemon=True).start()
    token = secrets.token_hex(24)
    env = dict(Platform__Port=origin.split(':')[-1], Platform__DataDir=str(root),
               Platform__RagOrigin=target, Platform__HermesOrigin=ao, AO_API_KEY=token,
               Platform__WorkspaceId='demo', Platform__RecoveryDriver='lab')
    scoped = '--scoped' in sys.argv
    if scoped:
        proxy.rag_key = secrets.token_hex(24)
        proxy.scope = dict(equipment='demo', project='training', repository='src',
                           generation='a'*32, software_build='DEMO-3.1')
        env.update(Platform__DocumentEquipment='demo', Platform__DocumentProject='training',
                   Platform__DocumentBuild='DEMO-3.1', Platform__DocumentGeneration='a'*32,
                   Platform__DocumentRepository='src', EQUIPMENT_RAG_API_KEY=proxy.rag_key)
    exe = ['dotnet', str(DLL)]
    def issue():
        return subprocess.check_output(exe+['--issue', 'assistant'], cwd=root,
                                       env={**os.environ, **env}, text=True).strip()
    key = issue()
    csrf = ''
    def call(path='', data=None, status=200, auth=None, **extra):
        headers = {'Authorization': 'Bearer '+(auth or key), 'Content-Type': 'application/json',
                   'Origin': origin, 'X-CSRF-Token': csrf, **extra}
        url = base+(path if path in ('session','restarts','audit') else 'assistant/chats'+path)
        req = Request(url+'?project_id=local', json.dumps(data).encode() if data else None, headers)
        try:
            res = http.open(req, timeout=12)
        except HTTPError as err:
            res = err
        with res:
            assert res.code == status, (path, res.code)
            return json.load(res)

    sid = '/'+uuid.uuid4().hex
    workspace = root/'workspace'
    workspace.mkdir()
    args = [sys.executable, '-m', 'hermes_equipment_poc.web_cli', '--workspace-id', 'demo',
            '--workspace-root', str(workspace), '--state-db', str(root/'ao.db'),
            '--equipment-rag-base-url', target, '--context-manager-base-url', target,
            '--context-model', 'local-chat', '--port', ao.split(':')[-1]]
    if '--adapter' in sys.argv:
        args = [sys.executable, '-I', str(DLL.parent/'Recovery'/'host.py'), 'hermes',
                ao.split(':')[-1], str(root), str(proxy.server_port), str(workspace),
                'demo', str(root/'ao.db'), target]
    try:
        with child(args, hermes, PLATFORM_INSTANCE=uuid.uuid4().hex, PLATFORM_CONTEXT_MODEL='local-chat', PYTHONPATH=str(hermes/'src'), AO_API_KEY=token,
                   EQUIPMENT_RAG_API_KEY=env.get('EQUIPMENT_RAG_API_KEY', ''),
                   CONTEXT_MANAGER_API_KEY=proxy.token):
            wait_for(lambda: http.open(ao+'/health').status == 200)
            with child(exe, root, **env):
                wait_for(lambda: call('session')['user_id']=='assistant')
                csrf = call('session')['csrf_token']
                call('restarts', status=403)
                call(sid+'/turns', dict(question='버전 누락'), 422)
                call('audit', status=403)
                call(auth=(root/'viewer.key').read_text().strip(), status=403)
                first = dict(version=0, question='E-024 알람의 점검 기록은?')
                call(sid+'/turns', first, 403, **{'X-CSRF-Token': 'fake'})
                call(sid+'/turns', dict(first, messages=[]), 422)
                result = call(sid+'/turns', first)['turns'][0]
                assert result['status']=='ok', result
                assert result['evidence'][0]['id']=='S1' and 'A/O Task:' not in result['answer']
                call(sid+'/turns', first, 409)
                assert len(proxy.prompts)==1
            with child(exe, root, **env):
                wait_for(lambda: call('session')['user_id']=='assistant')
                csrf = call('session')['csrf_token']
                if scoped:
                    proxy.scope['generation'] = 'b'*32
                    assert call(status=502)['code'] == 'SCOPE_MISMATCH'
                    assert call(sid, status=502)['code'] == 'SCOPE_MISMATCH'
                    call(sid+'/turns', dict(version=1, question='blocked'), status=502)
                    assert len(proxy.prompts) == 1
                    proxy.scope['generation'] = 'a'*32
                assert call(sid)['turns'][0]==result
                follow = dict(version=1, question='앞서 말한 기록을 다시 알려주세요.')
                turn = call(sid+'/turns', follow)['turns'][-1]
                assert turn['context_pairs']==1 and turn['status']=='ok', turn
                prompt = proxy.prompts[-1]['messages'][-1]['content']
                assert first['question'] in prompt and result['answer'] in prompt
                assert 'E-024' in proxy.queries[-1] and 'A/O Task:' not in prompt
                assert proxy.prompts[0]['session_id'] != proxy.prompts[1]['session_id']
                if scoped:
                    print('PASS scoped history, revoked grants and restored follow-up')
                    return
                second = '/'+uuid.uuid4().hex
                call(second+'/turns', dict(version=0,question='안녕하세요'))
                assert 'E-024' not in proxy.prompts[-1]['messages'][-1]['content']
                print('PASS restart, follow-up history, fresh ContextManager sessions and isolation')
                if browser:
                    browser(origin,key)
                proxy.fail = True
                failed = call(second+'/turns', dict(version=1,question='오류 시험'))['turns'][-1]
                assert failed['status']=='UPSTREAM', failed
                assert failed['task_id'].startswith('web-')
                proxy.fail = False
                for i in range(2,13):
                    tail=call(second+'/turns',dict(version=i,question=f'안녕하세요 {i}'))['turns'][-1]
                    assert tail['context_pairs']==min(i-1,10) and tail['status']=='ok', tail
                assert '오류 시험' not in proxy.prompts[-1]['messages'][-1]['content']
                call(second+'/delete',dict(version=13))
                call(second,status=404)
                old = key
                key = issue()
                call(status=401,auth=old)
                assert call()['items']==[]
                print('PASS failure, delete, role, key rotation and stale request guards')
    finally:
        proxy.shutdown()
        proxy.server_close()


def check(origin,key):
    from playwright.sync_api import sync_playwright
    with sync_playwright() as p:
        browser=p.chromium.launch(executable_path=os.getenv('CHROMIUM_PATH'))
        page=browser.new_page(viewport={'width':1440,'height':960},locale='ko-KR')
        page.set_default_timeout(8000)
        page.on('pageerror',lambda e:print(e))
        page.goto(origin+'/ai/')
        def login():
            page.locator('input[name=key]').fill(key)
            page.get_by_role('button',name='로그인').click()
            page.locator('.thread-list button').first.wait_for()
        login()
        page.get_by_text('새 대화',exact=True).first.click()
        def send(q,n):
            page.get_by_label('질문',exact=True).fill(q)
            page.get_by_role('button',name='전송').click()
            page.locator('.reply').nth(n-1).wait_for()
        send('로더 E-024 알람과 관련된 점검 이력을 찾아주세요.',1)
        send('앞서 말한 기록은 어떤 센서와 관련이 있나요?',2)
        page.locator('summary').last.click()
        page.get_by_text('이전 문답 1쌍 참조',exact=True).wait_for()
        page.set_viewport_size({'width':390,'height':844})
        assert page.evaluate('document.documentElement.scrollWidth')==390
        page.get_by_role('button',name='로그아웃').click()
        login()
        page.locator('.reply').nth(1).wait_for()
        page.get_by_role('button',name='대화 삭제').click()
        page.get_by_text('삭제 확인',exact=True).click()
        page.locator('.thread-list button').nth(2).wait_for(state='detached')
        print('PASS browser new, follow-up, evidence, mobile, login, reopen, delete')
        browser.close()


if __name__=='__main__':
    with tempfile.TemporaryDirectory() as temp:
        run(Path(temp), Path(sys.argv[1]).resolve(),check if '--ui' in sys.argv else None)
