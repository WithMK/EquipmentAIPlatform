# Phase 2 · EquipmentRAG 문서 검색과 인용 답변

문서 열람자가 포털에서 검색하거나 질문하면 플랫폼이 지정된 EquipmentRAG의 문서 API를 호출한다. 검색에는 생성 모델이 필요 없다. 답변 생성은 EquipmentRAG가 설정한 로컬 llama.cpp 또는 Ollama를 사용한다. Hermes와 ContextManager를 거치는 대화나 설비 제어는 이 경로에 포함되지 않는다.

## 폐쇄망 설치와 실행

1. 별도 EquipmentRAG 설치와 승인된 문서·임베딩 모델·로컬 답변 모델을 준비한다. 플랫폼 ZIP에 Python 환경, 모델, 사내 문서와 색인은 포함되지 않는다. 검증한 원본은 EquipmentRAG 17e8b0d다.
2. EquipmentRAG 루트에서 config/config.yaml을 바탕으로 config/config.local.yaml을 만든다. 기본 예시는 문서 기능이 꺼져 있다. document.enabled를 true로 지정하고 document.source_paths, equipment.name, 임베딩 모델, 색인 경로, llm.base_url과 모델 이름을 현장 환경에 맞춘다. 폐쇄망에서 승인한 내부 주소만 사용한다.
3. 문서 개정과 위치를 확인한다. 예를 들어 Loader.pdf 옆에 Loader.pdf.metadata.yaml을 둔다. 실제 최신 승인본에만 active와 is_latest를 설정한다. 색인 교체 전 백업하고 먼저 dry-run 결과를 검토한다.

```yaml
document_id: loader-manual
project: TrimProject
equipment: Trimming
unit: Loader
document_type: Maintenance Manual
revision: Rev.3
document_status: active
is_latest: true
```

```powershell
# EquipmentRAG의 Python 환경에서 실행
python -m app.document_indexer --config config/config.local.yaml --dry-run
python -m app.document_indexer --config config/config.local.yaml
python -m app.document_search "Loader" --config config/config.local.yaml
```

4. 기존 API가 있다면 해당 서버의 설정과 포트를 확인한다. 직접 실행 시 `python -m app.api --config config/config.local.yaml --port 8765`를 사용한다. [managed 모드](MANAGED.md)에서는 Platform의 RagLocalConfig를 true로 설정하고 실행기와 웹을 다시 시작한다. 이후 승인 절차로 EquipmentRAG를 시작한다. 같은 포트에 두 인스턴스를 띄우지 않는다.
5. Platform.exe 옆 appsettings.json의 Platform 설정을 확인한다. 아래 예시는 TrimProject로 고정한 경우다. 다른 프로젝트에서 예시 이름을 그대로 사용하면 검색 결과가 없을 수 있다.

```json
{
  "RagOrigin": "http://127.0.0.1:8765",
  "RagLocalConfig": true,
  "DocumentProject": "TrimProject",
  "DocumentTimeoutSeconds": 150
}
```

**DocumentProject 기본값은 빈 문자열이다.** 이 경우 EquipmentRAG에 설정된 설비의 최신 활성 문서를 프로젝트 구분 없이 검색한다. 여러 프로젝트의 색인이 섞여 있다면 키를 발급하기 전에 프로젝트를 지정한다. 필터는 문서별 접근 제어를 대신하지 않는다. 사용자별 권한 분리가 필요한 경우 색인·서비스·DataDir을 분리한다. 외부 실행 모드에서 RagLocalConfig는 적용되지 않는다.

6. 같은 DataDir을 사용하는 신뢰된 관리자가 플랫폼 폴더에서 키를 발급한다. 키 원문은 발급 시 한 번 표시한다. 이미 실행 중인 플랫폼은 키 변경을 다음 요청부터 반영한다.

```powershell
.\Platform.exe --issue reader
.\Platform.exe
```

7. 같은 PC에서 http://127.0.0.1:8780/ai/ 를 열어 reader 키로 로그인한다. 문서 검색 및 답변 화면은 /ai/documents다. viewer.key와 운영자·승인자 키에는 문서 권한이 없다. reader는 실행 관리와 감사에 접근할 수 없다. 키를 다시 발급하면 이전 키가 무효화된다. reader.sha256을 포함한 DataDir은 관리자가 보호한다. 이 역할은 개인별 사내 인증을 제공하지 않는다.

## 사용과 판정

- **문서 검색**은 질문과 유닛, 문서 유형, 상위 건수를 /v1/retrieve에 보낸다. 유닛과 문서 유형은 색인 메타데이터와 일치해야 한다. 검색 결과는 파일 수가 아닌 발췌 구간 수다. 개정, 절, 쪽, 슬라이드, 시트와 셀 범위는 원본 응답에 있는 항목만 표시한다.
- **답변 생성**은 /v1/answer에서 새로 검색한다. 인용은 같은 답변의 sources에만 연결한다. 예를 들어 [S2]를 누르면 해당 발췌가 펼쳐진다. 인용되지 않은 관련 문서에는 인용 표식을 붙이지 않는다. 파일을 직접 열거나 다운로드하지 않는다.
- 출처가 없거나 인용이 빠졌거나 출처 번호가 불일치하거나 길이 제한으로 잘린 답변은 숨긴다. 사용 가능한 원문 발췌는 계속 제공한다. 번호 일치 검사는 문장의 사실성이나 설비 작업의 안전성을 보증하지 않는다. 실제 조치 전 승인 문서와 개정을 확인한다.
- 상태 조회 성공은 색인이나 추론 성공을 보장하지 않는다. 오류가 발생하면 원본 문서 검색, 프로젝트와 유닛 필터, 모델 서버 상태 순으로 확인한다. 동시 요청은 한 건으로 제한한다. 대기 취소 후에도 원본 서버에서 이미 시작한 생성은 계속될 수 있다.
- 플랫폼은 질문과 답변을 DB나 브라우저 저장소에 기록하지 않는다. 결과는 현재 화면에만 유지한다. 원본 서버와 모델의 기록 정책은 별도다. 파일 경로 메타데이터는 반환하지 않으며 원문과 모델 출력 자체에는 민감 정보가 있을 수 있다.

## API와 검증

동일 출처 POST /ai/api/v1/documents/search 또는 /answer에 project_id=local을 붙인다. reader의 Bearer 키와 GET /ai/api/v1/session의 csrf_token을 X-CSRF-Token으로 전송한다. 요청 예시는 다음과 같다.

```json
{"query_text":"Loader 진공 알람 점검 항목","top_k":5,"unit":"Loader","document_type":"Maintenance Manual"}
```

질문 최대 1200자, top_k 1~10, 필터 각 80자, 생성 최대 1024 토큰, 응답 최대 1 MiB다. 제한 시간은 1~300초다. 응답 state는 results, answered, empty, unverified, incomplete 중 하나다. 오류 발생 시 다른 데이터나 가짜 답변으로 대체하지 않는다.

Live와 .NET Release 빌드 후 저장소에서 `python test/documents.py ../EquipmentRAG`를 실행한다. Python Playwright와 Chromium이 설치된 경우 --ui를 추가한다. CHROMIUM_PATH로 브라우저를 지정할 수 있다. 시험은 임시 SQLite FTS5, 합성 문서, 실제 EquipmentRAG HTTP 서버와 RagService, 고정 llama.cpp 전송 응답을 사용한다. 벡터 검색과 실제 LLM 추론은 현장 색인 및 모델로 별도 확인한다.

## R2 보호 모드

[EquipmentRAG R2 설정](https://github.com/WithMK/EquipmentRAG/blob/eb717459e042b886bd6789902134870234159028/docs/READ_ACCESS.md)에 따라 검증한 세대를 발행하고 키를 주입한다. 위의 기본 색인 절차는 기존 루프백용이다. R2에서는 발행본에 직접 색인하지 않는다.

Platform 설정 예시다. 실제 승인된 값으로 바꾸고 재시작한다.

```json
{
  "DocumentEquipment": "lab",
  "DocumentProject": "lab",
  "DocumentBuild": "DEMO-3.1",
  "DocumentGeneration": "0123456789abcdef0123456789abcdef",
  "DocumentRepository": "code",
  "AnalysisMachine": "TRIM_DEMO_001",
  "AnalysisHermes": false
}
```

- 문서 전용은 처음 네 설정과 플랫폼·RAG 서버의 EQUIPMENT_RAG_PORTAL_KEY가 필요하다. 검색만 허용하려면 RAG grant의 allow_answer를 false로 둔다. 서비스 읽기 키는 브라우저 로그인 키와 구분한다.
- DocumentProject만 설정한 기존 단독 포털은 기존 동작을 유지한다. 나머지 새 범위 설정이나 포털 전용 키를 하나라도 지정하면 보호 모드로 전환한다. 필수 설정 누락, 401·403 또는 배포 범위 불일치 시 RAG_SCOPE로 차단한다. 보호된 문서는 설비, 프로젝트, 문서 ID, 개정, 최신과 활성 상태를 확인한다. 모델 장애나 수치 불일치 시 hold_reason에 따른 안내와 허용된 원문만 표시한다.
- 보호 모드에서 [일반 대화](ASSISTANT.md)도 사용하려면 DocumentRepository와 별도 EQUIPMENT_RAG_API_KEY를 설정한다. 포털과 Hermes는 같은 RAG 주소와 검색 키를 사용해야 한다. RAG 서버에도 같은 값을 등록한다. 외부 Hermes의 실제 실행 설정은 포털이 제어하지 못하므로 전용 인스턴스로 분리한다.
- 일반 대화의 목록·이력 조회와 질문 전에 포털이 /v1/scope를 확인한다. 주소, 설비·프로젝트·저장소·빌드·세대가 달라지면 대화가 분리된다. 이전 이력은 자동 삭제되지 않는다. DB와 백업도 같은 접근 권한으로 보호한다. 일반 대화에서는 Hermes가 생성한 답변의 출처 번호와 종료 상태를 확인한다. [알람 분석](QUESTIONS.md)에서는 추가로 원문 일치를 강제한다.
- Release 빌드 후 `python test/documents.py ../EquipmentRAG --scoped --ui`와 `python test/assistant.py ../Hermes_equip --scoped`로 보호 경로를 확인한다. 첫 시험은 임시 FTS와 고정 모델 응답을 사용한다. 두 번째 시험은 실제 Hermes와 모의 RAG 서버에서 승인 취소 후 이력 접근과 전송을 차단하는지 확인한다.
