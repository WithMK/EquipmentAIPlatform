"""End-to-end check with the independent DatasetHub binary. No live shares required."""
from pathlib import Path
import json
import os
import subprocess
import sys
import tempfile
from urllib.request import Request

from backend import DLL, child, ports, http, wait_for
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from scripts.hub_export import demo


def prepare(root):
    fixture = root/'fixture'
    demo(fixture)
    m = json.loads((fixture/'snapshot.json').read_text())
    pcs = []
    for item in m['files']:
        pc = root/item['pc']
        hour = pc/'20260512'/'08시'
        hour.mkdir(parents=True)
        (hour/'station.log').write_bytes((fixture/(item['file_id']+'.log')).read_bytes())
        (hour.parent/'closed.json').write_text('{"revision":1,"files":1}')
        pcs.append(dict(id=item['pc'], root=str(pc)))
    machine = dict(id=m['machine'], enabled=True, synthetic=True, pcs=pcs,
                   deployment=m['deployment'], alarm_type=m['alarm_type'],
                   alarm_status=m['alarm_status'], execution_rule=m['execution_rule'])
    cfg = root/'collector.json'
    cfg.write_text(json.dumps(dict(storage=str(root/'storage'), first_day='20260512', machines=[machine])))
    return cfg


def test(root, hub):
    cfg = prepare(root)
    cmd = ['dotnet', hub/'src/Collector/bin/Release/net10.0/DatasetHub.dll', cfg,
           '--range', '20260512', '20260512']
    subprocess.run(cmd, check=True)
    api, rag, hermes = ports(3)
    exports = root/'storage/exports'
    env = dict(Platform__HubRoot=str(exports), Platform__HubMachines__0='TRIM_DEMO_001',
               Platform__Port=api.split(':')[-1], Platform__DataDir=str(root/'state'),
               Platform__RagOrigin=rag, Platform__HermesOrigin=hermes)
    exe = ['dotnet', str(DLL)]
    key = subprocess.check_output(exe+['--issue', 'analyst'], env={**os.environ, **env}, text=True).strip()

    def catalog():
        url = api+'/ai/api/v1/analysis/snapshots?project_id=local'
        with http.open(Request(url, headers={'Authorization': 'Bearer '+key})) as res:
            return json.load(res)

    with child(exe, root, **env):
        wait_for(catalog)
        progress = exports/'collector.json'
        rows = json.loads(progress.read_text())
        progress.write_text(json.dumps(rows+[dict(rows[0], machine='OTHER')]))
        assert len(catalog()['collection']['items']) == 1
        progress.write_text('invalid')
        assert not catalog()['collection']['available'] and catalog()['items'][0]['ready']
        seal = root/'CTRL01/20260512/closed.json'
        seal.rename(seal.with_suffix('.hold'))
        assert subprocess.run(cmd).returncode == 2
        assert any(r['state']=='MISSING' for r in catalog()['collection']['items'])
        from playwright.sync_api import sync_playwright
        with sync_playwright() as pw:
            browser = pw.chromium.launch(executable_path=os.getenv('CHROMIUM_PATH'))
            page = browser.new_page(viewport={'width': 1480, 'height': 1080}, locale='ko-KR')
            page.set_default_timeout(10000)
            page.goto(api+'/ai/')
            page.locator('input[name=key]').fill(key)
            page.get_by_role('button', name='로그인').click()
            page.get_by_text('폴더 또는 마감 파일 없음', exact=False).wait_for()
            page.get_by_text('6건', exact=True).wait_for()
            seal.with_suffix('.hold').rename(seal)
            subprocess.run(cmd, check=True)
            page.get_by_role('button', name='목록 새로고침').click()
            page.get_by_text('게시 완료 20260512', exact=False).wait_for()
            page.get_by_text('6건', exact=True).wait_for()
            assert len(catalog()['items']) == 1
            if os.getenv('SHOT'):
                page.screenshot(path=os.environ['SHOT'], full_page=True)
            page.set_viewport_size({'width': 390, 'height': 844})
            assert page.evaluate('document.documentElement.scrollWidth<=innerWidth')
            browser.close()
    print('PASS DatasetHub to portal, PC failure, preserved snapshot, recovery, role scope and UI')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as directory:
        test(Path(directory), Path(sys.argv[1]).resolve())
