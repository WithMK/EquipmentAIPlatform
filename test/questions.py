"""DatasetHub questions with actual Hermes Web + isolated RAG and model fixtures."""
from datetime import datetime, timedelta, timezone
from http.server import ThreadingHTTPServer
import hashlib
import json
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile
import threading
from urllib.error import HTTPError
from urllib.request import Request

from assistant import Proxy
from backend import DLL, ROOT, child, http, ports, wait_for
sys.path.insert(0, str(ROOT))
from scripts.hub_export import demo


def fixture(folder, day, revision):
    demo(folder)
    path = folder/'snapshot.json'
    meta = json.loads(path.read_text())
    meta.update(start=f'{day} 00:00:00.000', end=f'{day+timedelta(days=1)} 00:00:00.000',
                collected_at=f'{day+timedelta(days=1)} 02:00:00.000', revision=revision)
    meta['complete_through'] = meta['end']
    for item in meta['files']:
        log = folder/(item['file_id']+'.log')
        data = log.read_bytes().replace(b'2026-05-12', str(day).encode())
        if revision == 2:
            data = data.replace(b'08:02:01.', b'08:02:05.')
        log.write_bytes(data)
        item['sha256'] = hashlib.sha256(data).hexdigest()
    path.write_text(json.dumps(meta))
    return path


def run(root, hermes):
    api, ao = ports(2)
    proxy = ThreadingHTTPServer(('127.0.0.1', 0), Proxy)
    proxy.prompts, proxy.queries, proxy.fail, proxy.token = [], [], False, secrets.token_hex(24)
    threading.Thread(target=proxy.serve_forever, daemon=True).start()
    proxy.rag_key = secrets.token_hex(24)
    proxy.scope = dict(equipment='demo', project='training', repository='src',
                       generation='a'*32, software_build='DEMO-3.1')
    target = 'http://127.0.0.1:'+str(proxy.server_port)
    secret = secrets.token_hex(24)
    folder = root/'exports'
    day = datetime.now(timezone(timedelta(hours=9))).date()-timedelta(days=1)
    for i in range(7):
        fixture(folder/str(i), day-timedelta(days=i), 1)
    newest = fixture(folder/'corrected', day, 2)
    machine = 'TRIM_DEMO_001'
    env = dict(Platform__Port=api.split(':')[-1], Platform__DataDir=str(root/'state'),
               Platform__HubMachines__0=machine, Platform__HubRoot=str(folder),
               Platform__RagOrigin=target, Platform__HermesOrigin=ao, AO_API_KEY=secret,
               Platform__AnalysisMachine=machine, Platform__DocumentEquipment='demo',
               Platform__DocumentBuild='DEMO-3.1', Platform__DocumentGeneration='a'*32,
               Platform__DocumentProject='training', Platform__DocumentRepository='src',
               EQUIPMENT_RAG_API_KEY=proxy.rag_key,
               Platform__WorkspaceId='demo', Platform__AnalysisHermes='true')
    exe = ['dotnet', str(DLL)]
    def issue(role):
        return subprocess.check_output(exe+['--issue', role], env={**os.environ, **env}, text=True).strip()
    key = issue('analyst')
    other = issue('assistant')
    csrf = ''

    def request(question='', status=200, auth=key, forgery=False, **kw):
        headers = {'Authorization':'Bearer '+auth, 'Origin':api, 'Content-Type':'application/json',
                   'X-CSRF-Token':'bad' if forgery else csrf}
        data = dict(machine=machine, question=question)
        data.update(kw)
        req = Request(api+'/ai/api/v1/'+('analysis/ask?project_id=local' if question else 'session'),
                      json.dumps(data).encode() if question else None, headers)
        try:
            res = http.open(req, timeout=20)
        except HTTPError as e:
            res = e
        with res:
            value = json.load(res)
            assert res.status == status, (question, res.status, value.get('code'))
            return value

    workspace = root/'workspace'
    workspace.mkdir()
    args = [sys.executable, '-m', 'hermes_equipment_poc.web_cli', '--workspace-id', 'demo',
            '--workspace-root', str(workspace), '--state-db', str(root/'ao.db'),
            '--equipment-rag-base-url', target, '--context-manager-base-url', target,
            '--context-model', 'local-chat', '--port', ao.split(':')[-1]]
    with child(args, hermes, PYTHONPATH=str(hermes/'src'), AO_API_KEY=secret, EQUIPMENT_RAG_API_KEY=proxy.rag_key,
               CONTEXT_MANAGER_API_KEY=proxy.token):
        wait_for(lambda: http.open(ao+'/health').status == 200)
        with child(exe, root, **env):
            wait_for(request)
            csrf = request()['csrf_token']
            request('알람',403,auth=other)
            request('알람',403,forgery=True)
            request('알람',400,sql='irrelevant')
            request('알람',422,machine='OTHER')
            for q in ['설비 재시작', '최근 8일 알람', 'CTRL99 알람', 'E-024와 E-037 비교', '오늘 알람', '날씨 알려줘']:
                request(q,422)
            first = request('어제 가장 많이 발생한 알람은?')['result']
            assert first['total']==6 and first['rank'][0]==dict(code='E-024', count=3)
            assert first['days'][0]['revision']==2
            detail = request('그 알람 직전 로그는?',previous=first['plan'])['result']
            assert detail['total']==3 and '12초 전' in detail['preceding']
            assert request('지난 7일 알람')['result']['total']==42
            follow = request('LOT-A 제외하고',previous=first['plan'])['result']
            assert follow['total']==3 and follow['excluded']==13
            assert request('SIDE01만',previous=follow['plan'])['result']['total']==1
            assert request('로그 몇 건이야?')['result']['total']==27
            assert request('최근 7일 알람 추이')['result']['total']==42
            values = request('최근 일주일 동안 Align 동작 시간이 증가했어?')['result']['trend']
            assert len(values)==7 and values[-1]['median']==3500 and values[0]["median"]==2500 and values[-1]["change"]==40
            assert '40.0% 증가' in request('최근 일주일 Align 동작 시간')['result']['answer']
            assert not proxy.prompts
            assert request('E-999 알람',review=True)['advice']['status']=='NEED_CODE'
            assert not proxy.prompts
            for field in proxy.scope:
                saved = proxy.scope[field]
                proxy.scope[field] = 'other'
                held = request('E-024 알람',review=True)
                assert held['result']['total'] == 3 and held['advice']['status'] == 'SCOPE_MISMATCH'
                assert not proxy.prompts and not proxy.queries
                proxy.scope[field] = saved
            result = request('E-024 발생 직전 로그와 관련 코드 알려줘',review=True)
            assert result['result']['total']==3 and result['result']['focus']['line']==20
            assert result['advice']['status']=='ok' and result['advice']['evidence'][0]['id']=='S1'
            assert all(x not in str(proxy.prompts)+str(proxy.queries) for x in [machine,'LOT-A','정렬 시간 초과','직전 로그'])
            proxy.wrong_text = True
            held = request('E-024 알람', review=True)
            assert held['result']['total'] == 3 and held['advice'] == {'status': 'UNVERIFIED'}, held['advice']
            proxy.wrong_text = False
            proxy.fail = True
            broken = request('E-024 알람',review=True)
            assert broken['result']['total']==3 and broken['advice']['status']!='ok'
            proxy.fail = False
            saved = newest.read_bytes()
            newest.write_text(json.dumps(dict(json.loads(saved),complete=False)))
            assert request('알람',422)['code']=='INCOMPLETE'
            newest.write_bytes(saved)
            missing = folder/'5/snapshot.json'
            missing.rename(missing.with_suffix('.hold'))
            assert request('최근 일주일 알람',422)['code']=='GAP'
            missing.with_suffix('.hold').rename(missing)
            if '--ui' in sys.argv:
                ui(api,key)
    proxy.shutdown()
    proxy.server_close()
    print('PASS questions, follow-up, 7 days, revisions, gaps, role, CSRF, Hermes, privacy, model failure')


def ui(api,key):
    from playwright.sync_api import sync_playwright
    with sync_playwright() as pw:
        browser = pw.chromium.launch(executable_path=os.getenv('CHROMIUM_PATH'))
        page = browser.new_page(viewport={'width':1480, 'height':1000}, locale='ko-KR')
        page.set_default_timeout(10000)
        page.goto(api+'/ai/')
        page.locator('input[name=key]').fill(key)
        page.get_by_role('button',name='로그인').click()
        page.get_by_role('button',name='AI Assistant',exact=True).click()
        page.get_by_role('button',name='가장 많이 발생한 알람은?').click()
        page.get_by_text('알람 6건 중',exact=False).wait_for()
        page.get_by_role('checkbox').check()
        page.get_by_role('button',name='E-024 직전 로그와 조치 이력').click()
        page.get_by_text('E-024 발생 알람은 3건입니다.').wait_for()
        page.get_by_text('진공 센서 점검 이력을 확인하세요.',exact=False).wait_for()
        if os.getenv('SHOT'):
            page.screenshot(path=os.environ['SHOT'], full_page=True)
        page.set_viewport_size({'width':390,'height':844})
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
        page.get_by_role('button',name='새 질문 시작').click()
        assert not page.locator('.qa-turn').count()
        browser.close()


with tempfile.TemporaryDirectory() as tmp:
    run(Path(tmp),Path(sys.argv[1]).resolve())
