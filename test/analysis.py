"""Run after building the live portal and Release backend."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from urllib.request import Request
from urllib.error import HTTPError
from backend import DLL, ROOT, child, ports, wait_for, http

sys.path.insert(0, str(ROOT))
from scripts.hub_export import demo


def browser(api, key):
    from playwright.sync_api import sync_playwright
    with sync_playwright() as pw:
        chrome = pw.chromium.launch(executable_path=os.getenv('CHROMIUM_PATH'))
        page = chrome.new_page(viewport={'width': 1480, 'height': 1020}, locale='ko-KR')
        page.goto(api + '/ai/')
        page.locator('input[name=key]').fill(key)
        page.get_by_role('button', name='로그인').click()
        page.get_by_text('DemoAlign.cs:124', exact=True).wait_for()
        page.locator('input[name=compare_at]').fill('2026-05-12T08:10')
        page.get_by_role('button', name='분석 적용').click()
        page.get_by_text('133.3%', exact=True).wait_for()
        page.get_by_role('button', name='E-037 1건').click()
        page.get_by_text('연결된 코드·조치 이력이 없습니다.').wait_for()
        page.get_by_role('button', name='전체 로그', exact=True).click()
        page.get_by_text('27건', exact=True).wait_for()
        page.get_by_role('button', name='다음', exact=True).click()
        page.get_by_text('2 / 2', exact=True).wait_for()
        page.get_by_role('button', name='알람만', exact=True).click()
        page.get_by_text('DemoAlign.cs:124', exact=True).wait_for()
        if os.getenv('SHOT'):
            page.screenshot(path=os.environ['SHOT'], full_page=True)
        page.set_viewport_size({'width': 390, 'height': 844})
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
        chrome.close()


def run(temp):
    api, rag, hermes = ports(3)
    root = temp/'exports'
    folder = root/'sample'
    demo(folder)
    exe = ['dotnet', str(DLL)]
    env = dict(Platform__HubRoot=str(root), Platform__HubMachines__0='TRIM_DEMO_001',
               Platform__Port=api.split(':')[-1], Platform__DataDir=str(temp/'state'),
               Platform__RagOrigin=rag, Platform__HermesOrigin=hermes)
    key = subprocess.check_output(exe+['--issue', 'analyst'], env={**os.environ, **env}, text=True).strip()
    token = ''

    def request(path, body=None, status=200, auth=key, csrf=True):
        headers = {'Authorization': 'Bearer '+auth, 'Content-Type': 'application/json', 'Origin': api}
        if csrf:
            headers['X-CSRF-Token'] = token
        url = api+'/ai/api/v1/'+path+('' if path == 'session' else '?project_id=local')
        try:
            res = http.open(Request(url, None if body is None else json.dumps(body).encode(), headers), timeout=5)
        except HTTPError as ex:
            res = ex
        with res:
            payload = json.load(res)
            assert res.status == status, (res.status, payload.get('code'))
            return payload

    with child(exe, temp, **env):
        wait_for(lambda: request('session'))
        token = request('session')['csrf_token']
        request('analysis/snapshots', status=403, auth=(temp/'state/viewer.key').read_text().strip())
        manifest = folder/'snapshot.json'
        original = manifest.read_bytes()

        def catalog():
            item, = request('analysis/snapshots')['items']
            assert 'directory' not in item and item['synthetic']
            return item

        def report(status=200, csrf=True, **query):
            return request('analysis/report', dict(snapshot=item['id'], **query), status, csrf=csrf)

        item = catalog()
        report(403, csrf=False)
        report(400, path='/tmp')
        report(422, pc='elsewhere')
        result = report(compare_at='2026-05-12 08:10:00.000')
        assert (result['total'], result['alarms'], result['unique']) == (27, 6, 3)
        assert result['pair_errors'] == result['rejected'] == 1
        assert result['focus']['operation'] == 'E-024' and result['references']
        assert result['focus']['product'] == '' and len(result['context']) == 5
        assert report(code='E-037')['references'] == []
        assert report(pc='SIDE01')['alarms'] == 2
        assert report(exclude_lot='LOT-A')['alarms'] == 3
        assert len(report(alarms_only=False, page=1)['items']) == 7
        d, = result['duration']
        assert (d['baseline'], d['median'], d['prior_p95'], d['p95']) == (1500, 3500, 2000, 4000)
        if '--ui' in sys.argv:
            browser(api, key)
        log = folder/'f001.log'
        raw = log.read_bytes()
        log.write_bytes(raw+b'!')
        assert report(422)['code'] == 'HASH_MISMATCH'
        log.write_bytes(raw)
        meta = json.loads(original)
        manifest.write_text(json.dumps(dict(meta, missing=['SIDE01'])))
        report(404)
        item = catalog()
        assert not item['ready'] and report(422)['code'] == 'INCOMPLETE'
        manifest.write_text(json.dumps(dict(meta, execution_rule='none')))
        item = catalog()
        assert report()['duration'] is None
        changed = raw.replace(b'08:02:01.', b'08:02:00.').replace(b'08:07:02.', b'08:07:00.')
        log.write_bytes(changed)
        meta['files'][0]['sha256'] = hashlib.sha256(changed).hexdigest()
        manifest.write_text(json.dumps(meta))
        item = catalog()
        assert report(compare_at='2026-05-12 08:10:00.000')['duration'][0]['change'] is None
        for data, reason in [
            (raw.replace(b'08:02:01.', b'08:01:59.'), 'REVERSED'),
            (raw.replace(b'ExecId=A1', b'ExecId=A0'), 'OVERLAP'),
            (raw.replace(b'ExecId=A0', b'unknown'), 'NO_ID'),
            (raw.replace(b'RCP-07', b'RCP-08', 1), 'CONFLICT'),
        ]:
            log.write_bytes(data)
            meta['files'][0]['sha256'] = hashlib.sha256(data).hexdigest()
            manifest.write_text(json.dumps(meta))
            item = catalog()
            narrowed = report(to='2026-05-12 08:05:00.000')
            assert not narrowed['duration'] and reason in [i['reason'] for i in narrowed['issues']]
        meta['files'][0]['file_id'] = '../outside'
        manifest.write_text(json.dumps(meta))
        request('analysis/snapshots', status=422)


with tempfile.TemporaryDirectory() as tmp:
    run(Path(tmp))
print('DatasetHub analysis OK')
