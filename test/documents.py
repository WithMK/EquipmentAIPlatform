"""Run with the original EquipmentRAG checkout. Only temporary FTS data, no production model."""
import json
import os
import secrets
import subprocess
import sys
import tempfile
import threading
from dataclasses import replace
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request

from backend import DLL, child, ports, wait_for, http

rag = Path(sys.argv[1]).resolve()
sys.path.insert(0, str(rag))
from app.api import ApiApplication, EquipmentRagHttpServer, load_config
from app.llm.llama_client import LlamaCppClient
from app.models.document_models import DocumentChunkMetadata
from app.rag_service import RagService
from app.retrieval.sqlite_fts import SQLiteFtsStore
from app.vectorstore.chroma_store import VectorRecord


class NoVectors:
    def search(self, *args, **kwargs):
        return []


class Completion:
    calls = 0
    answer = '진공 알람 이력에는 발생 시각과 유닛 번호를 기록합니다. [S1]\n\n점검표에서 알람 코드와 조치 내역도 확인할 수 있습니다. [S2]'
    finish = 'stop'

    def __call__(self, url, body, headers, timeout):
        self.calls += 1
        prompt = json.loads(body)['messages'][-1]['content']
        assert 'SOURCE S1 BEGIN' in prompt and 'SOURCE S2 BEGIN' in prompt
        return json.dumps(dict(model='시험 응답', choices=[
            dict(message=dict(content=self.answer), finish_reason=self.finish)])).encode()


def run(root, browser=None):
    config = load_config(str(rag/'config/config.yaml'))
    config = replace(config, search=replace(config.search, mode='hybrid', lexical_backend='sqlite_fts5'))
    scoped = '--scoped' in sys.argv
    folder = root/('a'*32) if scoped else root
    folder.mkdir(exist_ok=True)
    store = SQLiteFtsStore(folder/'lexical.db')
    store.open()
    for i, name in enumerate(['알람 이력 관리.pdf', '정기 점검표.xlsx', '이전판.pdf', '범위외.pdf', '폐기.pdf']):
        meta = DocumentChunkMetadata(document_id=f'doc-{i}', source_path='/private/'+name,
                                     file_name=name, file_extension=Path(name).suffix, chunk_index=0,
                                     project='other' if i == 3 else 'demo', equipment=config.equipment.name,
                                     unit='Loader', revision='Rev. 3', is_latest=i != 2,
                                     document_status='obsolete' if i == 4 else 'active',
                                     document_type='점검표' if i == 1 else '유지보수 매뉴얼',
                                     section='알람 기록', page=0 if i == 1 else 24,
                                     sheet='이력' if i == 1 else '', cell_range='B4:E4' if i == 1 else '')
        text = '진공 알람 발생 시각과 유닛 번호를 기록한다.' if i != 1 else '알람 코드 | 조치 내역 | 담당자'
        store.upsert([VectorRecord(str(i), text, [1.0], meta)])
    model = Completion()
    if scoped:
        from app.config import ReadGrant
        # Isolated FTS fixture. The EquipmentRAG suite tests generation publication.
        os.environ['EQUIPMENT_RAG_PORTAL_KEY'] = secrets.token_hex(24)
        grant = ReadGrant('EQUIPMENT_RAG_PORTAL_KEY', config.equipment.name, 'TEST', 'a'*32,
                          project='demo', allow_answer=True)
        (folder/'chroma').mkdir()
        (folder/'chroma/chroma.sqlite3').touch()
        config = replace(config, read_access=(grant,), generation_id=grant.generation,
                         generation_root=root, generation_sources=('document',),
                         search=replace(config.search, lexical_path=folder/'lexical.db'),
                         chromadb=replace(config.chromadb, path=folder/'chroma'))

    def factory(cfg, source_type):
        assert source_type == 'document'
        return RagService(cfg, source_type='document', search=NoVectors(), lexical_store=store,
                          llm_client=LlamaCppClient(cfg.llm, transport=model))

    server = EquipmentRagHttpServer(('127.0.0.1', 0), ApiApplication(config, service_factory=factory))
    threading.Thread(target=server.serve_forever, daemon=True).start()
    origin, hermes = ports(2)
    env = dict(Platform__Port=origin.split(':')[-1], Platform__DataDir=str(root),
               Platform__RagOrigin=f'http://127.0.0.1:{server.server_port}', Platform__HermesOrigin=hermes,
               Platform__RecoveryDriver='lab', Platform__DocumentProject='demo')
    if scoped:
        env.update(Platform__DocumentEquipment=grant.equipment, Platform__DocumentBuild=grant.software_build,
                   Platform__DocumentGeneration=grant.generation)
    exe = ['dotnet', str(DLL)]
    reader = subprocess.check_output(exe+['--issue', 'reader'], cwd=root, text=True,
                                     env={**os.environ, **env}).strip()
    csrf = ''

    def api(path, data=None, status=200, key=reader, **extra):
        headers = {'Origin': origin, 'Authorization': 'Bearer '+key,
                   'Content-Type': 'application/json', 'X-CSRF-Token': csrf, **extra}
        req = Request(origin+'/ai/api/v1/'+path+'?project_id=local',
                      json.dumps(data).encode() if data else None, headers)
        try:
            res = http.open(req, timeout=8)
        except HTTPError as err:
            res = err
        with res:
            payload = json.load(res)
            assert res.code == status, (res.code, path, payload.get('code'))
            return payload

    with child(exe, root, **env):
        wait_for(lambda: api('session')['user_id'] == 'reader')
        csrf = api('session')['csrf_token']
        search, answer = 'documents/search', 'documents/answer'
        data = dict(query_text='진공 알람', top_k=5)
        api('restarts', status=403)
        api('audit', status=403)
        api(search, data, 403, key=(root/'viewer.key').read_text().strip())
        api(answer, data, 403, Origin='http://invalid.test')
        api(answer, data, 403, **{'X-CSRF-Token': 'incorrect'})
        api(search, dict(data, source_type='all'), 422)
        api(search, dict(data, top_k=11), 422)
        hits = api(search, data)
        assert hits['state'] == 'results' and len(hits['sources']) == 2
        assert '/private/' not in str(hits) and hits['sources'][0]['page'] == 24
        assert hits['sources'][1]['cell_range'] == 'B4:E4'
        assert len(api(search, dict(data, document_type='점검표'))['sources']) == 1
        assert api(answer, dict(data, unit='Other'))['state'] == 'empty' and model.calls == 0
        print('PASS roles, origin, filters, FTS results, empty and location metadata')
        result = api(answer, data)
        assert result['citations'] == ['S1', 'S2'] and result['answer'] == model.answer
        if browser:
            browser(origin, reader)
        for model.answer in ('no references', '[S1] [S99]', '[D1]', '[S1] [S1, S99]'):
            result = api(answer, data)
            assert result['state'] == 'unverified' and result['answer'] is None
        if scoped:
            model.answer = '900ms [S1]'
            held = api(answer, data)
            assert not held['answer'] and held['hold_reason'] == 'unsupported_claim'
            assert len(held['sources']) == 2
        model.answer, model.finish = 'cut [S1]', 'length'
        assert api(answer, data)['state'] == 'incomplete'
        server.shutdown()
        server.server_close()
        store.close()
        api(answer, data, 502)
        print('PASS cited answers, missing/invalid citations, truncation and outage')


def browser_check(origin, key):
    from playwright.sync_api import sync_playwright

    with sync_playwright() as p:
        options = {'executable_path': os.environ['CHROMIUM_PATH']} if os.getenv('CHROMIUM_PATH') else {}
        browser = p.chromium.launch(**options)
        page = browser.new_page(viewport={'width': 1380, 'height': 870}, locale='ko-KR')
        page.set_default_timeout(8000)
        page.goto(origin+'/ai/')
        page.locator('input[name=key]').fill(key)
        page.get_by_role('button', name='로그인').click()
        page.locator('#question').fill('진공 알람 발생 시 어떤 항목을 기록해야 하나요?')
        page.get_by_role('button', name='문서 검색', exact=True).click()
        page.get_by_text('검색 결과').wait_for()
        assert page.locator('.evidence').count() == 2
        page.get_by_role('button', name='답변 생성').click()
        page.locator('.answer button').last.click()
        assert page.locator('#evidence-S2').get_attribute('aria-expanded') == 'true'
        assert '조치 내역' in page.locator('.excerpt').inner_text()
        page.set_viewport_size({'width': 390, 'height': 820})
        assert page.evaluate('document.documentElement.scrollWidth') == 390
        page.get_by_label('유닛').fill('unknown')
        assert not page.locator('.answer').count()
        page.get_by_role('button', name='답변 생성').click()
        page.get_by_text('검색된 문서가 없습니다.').wait_for()
        page.get_by_role('button', name='로그아웃').click()
        page.locator('input[name=key]').wait_for()
        browser.close()
        print('PASS Chromium search, citation navigation, mobile layout, empty and logout')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as folder:
        run(Path(folder), browser_check if '--ui' in sys.argv else None)
