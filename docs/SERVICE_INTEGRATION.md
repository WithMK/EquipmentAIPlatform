# 서비스 연동 설계

**[Phase 3C · AI Assistant 설비 분석](../apps/backend/QUESTIONS.md)** · analyst 키로 알람 순위, 직전 로그와 동작 시간 추이를 질문한다. DatasetHub 집계와 선택적 Hermes 문서 인용을 구분해 표시한다.

**[Phase 3B · DatasetHub 자동 수집](../apps/backend/COLLECTION.md)** · 수집기가 날짜별 마감 자료를 읽고 전일·미완료분을 재점검한다. 포털에서 PC별 실패와 확정 개정을 확인한다.

**[Phase 3A · 설비 로그·알람 분석](../apps/backend/ANALYSIS.md)** · analyst 전용 화면에서 DatasetHub 규격의 확정 파일을 읽고 알람별 원본 행과 동작 소요 시간을 확인한다. 합성 로그로 검증했으며 현장 표본과 마감 방식의 대조는 남아 있다.

[전체 구조](ARCHITECTURE.md)와 [프로젝트 간 책임](ECOSYSTEM_ARCHITECTURE.md)을 구현하기 위한 계약 초안이다. **기존 호출**은 저장소에 명시된 인터페이스를 뜻한다. 사내 배포본의 호환성은 실제 연결 시험으로 확인한다. **제안**은 신규 개발 범위다.

## Phase 1 운영 계약

[상태 판정과 승인 절차](phase1/OPERATIONS.md) · [플랫폼 OpenAPI](phase1/openapi.json) · [합성 응답](phase1/services.example.json)

운영 상태 조회에는 플랫폼 전용 API를 사용한다. 아래 분석 실행 계약은 후속 단계다. Hermes의 로컬 전용 UI와 RAG의 생존 검사를 다중 사용자 업무 준비의 근거로 사용하지 않는다.

## 기존 호출과 변경 범위

| 연결 | 상태 | 통합 시 확인할 내용 |
|---|---|---|
| 포털 → Hermes A/O | [AI Assistant](../apps/backend/ASSISTANT.md) · POST /v1/chat/completions | 대화별 이력 분리, 이전 문답 한도, 키·모델 설정, 현재 작업 ID와 근거 |
| 포털 → EquipmentRAG | [문서 열람](../apps/backend/DOCUMENTS.md) · POST /v1/retrieve, POST /v1/answer | 문서 전용 최신 활성본, 프로젝트 범위, 같은 응답의 출처 번호와 개정 |
| A/O → EquipmentRAG | [기존 호출](https://github.com/WithMK/Hermes_equip) · `GET /health`, `POST /v1/retrieve` | 프로젝트 필터, 문서·코드 출처 ID, 자료 교체 후 재색인, 검색 실패 표시 |
| A/O → C/M → llama.cpp | 기존 A/O 호출 경로 `POST /v1/chat/completions` | 실제 C/M 인증·요청·응답·세션·요약·토큰 한도·오류를 먼저 기록한다. 호환 서비스가 있으면 재사용한다. |
| Control Center → 각 서비스 | 제안 · 상태 어댑터 | 프로세스 생존, 업무 준비 여부, 버전, 최근 성공 시각, 연결 오류를 구별한다. 미지원 항목은 미확인으로 표시한다. |
| A/O → Analysis Agent | 제안 · 등록된 Tool만 호출 | Hermes Core는 유지한다. 작업 ID와 분석 실행 ID를 연결하고 완료 결과를 승인된 경로에 저장한다. |
| Analysis Agent → DatasetHub | 제안 · 읽기 API 또는 불변 파일 내보내기 | 수집 완료 범위, 원본 위치, 해시, 누락·개정 이력, 설비별 권한 |
| Studio ↔ 포털 | 제안 · 선택 범위 전달과 복귀 링크 | 동일 사용자의 제품·검사 조회 권한을 각 서버가 다시 확인한다. Mock과 실제 데이터를 명시적으로 구분한다. |

### 업무별 호출 순서

- **지식 질문**은 A/O가 RAG에서 문서·코드를 찾고 C/M을 통해 모델에 전달한다. 검색 실패 시 출처를 지어내지 않는다.
- **알람 조사**는 읽기 Tool이 발생 시각 전후의 이벤트를 가져오고 A/O가 관련 코드·대응 사례를 조회한다. 당시 배포 개정을 확인할 수 없으면 원인 후보로만 표시한다.
- **정량 분석**은 사용자의 요청 또는 승인된 예약에서 시작한다. A/O가 분석을 위임하고 검증된 수치를 전달받은 뒤 필요한 문서 근거를 붙인다. 생성 코드에는 RAG·C/M·Hub 호출 권한을 주지 않는다.

## 신규 분석 모듈의 공개 계약

초기 대상은 “어제 동일 Recipe에서 느려진 동작이 특정 LOT에 집중됐는가?”이다. 단독 시험은 CLI와 합성 파일로 실행하고, 통합 시 같은 분석 로직에 A/O 클라이언트와 Hub 어댑터를 연결한다. HTTP 경로는 분리 실행 시의 제안이다.

| A/O Tool 후보 | 내부 API 후보 | 동작 |
|---|---|---|
| `analysis_submit` | `POST /v1/runs` | 프로젝트·목표·설비·Recipe·동작·기준 기간·관측 기간·분석 규칙 버전을 제출한다. 202와 실행 ID를 반환한다. |
| `analysis_status` | `GET /v1/runs/{run_id}` | 진행 단계·시도 횟수·보류 사유를 조회한다. |
| `analysis_result` | 같은 조회의 완료 결과 | 검증된 수치, 표본·제외 수, 입력 ID, 원문 위치, 보고서 해시를 반환한다. |
| `analysis_cancel` | `POST /v1/runs/{run_id}/cancel` | 취소를 요청하고 격리 실행 종료 확인 후 상태를 확정한다. |

- 호출자는 코드·SQL·명령줄·임의 파일 경로를 지정할 수 없다. 프로젝트와 설비 권한은 접수·실행·조회·취소·다운로드마다 확인한다. 예약도 등록 시 허용 범위와 현재 권한 안에서만 실행한다.
- `task_id`는 Hermes의 사용자 작업, `run_id`는 분석 실행, `snapshot_id`는 고정 입력, `attempt`는 실행 시도다. 호출자와 프로젝트별로 같은 `Idempotency-Key`와 동일 요청은 기존 실행을 반환한다. 같은 키에 본문이 다르면 409를 반환한다.
- 기본 흐름은 `queued → freezing → planning → running → verifying → completed`이다. 데이터 지연은 `waiting_data`, 근거 부족은 `review_required`, 복구 불가 오류는 `failed`, 취소 완료는 `cancelled`로 기록한다. 완료 전에는 확정 보고서를 노출하지 않는다.
- 분석 기록에는 실행별 모델·정책·규칙 버전, 생성 코드, 입력과 결과 해시, 오류·수정 이력을 보존한다. 보고서에는 관측 사실, 가설, 반대 근거, 엔지니어 확인 항목을 분리한다.
- [Hermes의 EvidenceReference](https://github.com/WithMK/Hermes_equip/blob/main/src/hermes_equipment_poc/orchestrator/models.py)는 현재 `code`와 `document`만 받는다. 초기에는 검증 후 보고서를 A/O 작업 공간에 저장하고 `ArtifactReference`로 전달한다. 수치를 문서 인용으로 위장하지 않는다. 새 근거 타입은 선택·검증·직렬화·화면 계약을 함께 변경할 때 도입한다.

## 입력 데이터와 재현 조건

1. [Hub 수집 설계](https://github.com/WithMK/DatasetHub/blob/main/docs/system-design.md)의 기본 예약은 하루 한 번 전일·미완료분 수집이다. 1~5분 확인은 기본 비활성이다. **24시간 대기와 실시간 데이터는 구분한다.** 화면에 최근 수집 성공, 분석 가능한 마지막 연속 시각, 보고서 생성 시각을 각각 표시한다.
2. Hub가 확정한 입력 목록에는 설비·PC·시간대·시작 포함/종료 제외 기간·완료 범위·누락 구간·파서 버전·파일 ID와 개정·해시·행 수를 둔다. 필요한 PC 중 하나라도 미완료면 대기한다. 늦게 도착한 파일은 새 개정으로 재분석하고 이전 결과와 연결한다.
3. [SEM_LOG 2.0 입력 규약](https://github.com/WithMK/DatasetHub/blob/main/docs/standard-log-input.md)에 따라 탭 11열과 빈 값을 유지한다. 원본은 `FileId + LineNumber`로 추적한다. 합의된 실행 키로 Start와 End를 연결하고 중첩·역전·불완전 건은 이유별로 센다. 식별 규칙이 없으면 동작 시간 계산을 보류한다.
4. 같은 설비·PC·Recipe·Scope·동작·배포 버전에서 유효한 쌍의 소요 시간(ms)을 비교한다. 기간별 표본 수와 중앙값, p95, LOT 제외 결과를 함께 제시한다. 기준 중앙값이 0이면 증감률을 계산하지 않는다. 병렬 동작의 합을 전체 Cycle Time으로 보고하지 않는다.
5. 분할 전 ParentProductId와 분할 후 ProductId를 구분한다. InspectionRunId와 InspectionId 대응, 재검 판정, 분모 규칙은 합의 후 적용한다. 이미지 일치나 불량 원인을 시간 근접만으로 단정하지 않는다.

## Level 4 실행과 운영

이 문서에서 Level 4는 승인된 범위 안에서 로컬 모델이 분석 계획과 Python 코드를 생성하고, 실행 오류를 수정하며, 독립 검증을 거쳐 보고하는 수준이다. 설비 조작이나 자체 배포는 포함하지 않는다.

| 단계 | 필수 제한과 실패 처리 |
|---|---|
| 예약·계획 | 목표별 예약 주체는 하나로 둔다. 새 입력이 없으면 정기 분석의 모델 호출을 건너뛴다. 데이터의 지시문은 실행 권한을 바꾸지 못한다. |
| 실행 | 허용 열만 읽기 전용으로 전달한다. 네트워크·호스트 공유·자격증명이 없는 일회용 VM 등에서 실행하고 크기 제한이 있는 JSON만 회수한다. 시간·CPU·메모리·호출 수를 제한한다. |
| 수정 | 시범값은 오류 수정 최대 2회, 전체 작업 10분이다. 한도 소진은 검토로 보내고 정책 위반은 즉시 중단한다. 격리 실패 시 호스트 실행을 금지한다. |
| 검증 | 신뢰된 고정 함수가 원본 행에서 표본·기간·제외 사유·수치·단위를 독립 재계산한다. 불일치나 검증 함수가 없는 새 지표는 게시하지 않는다. |
| 복구 | 재시작 시 이전 실행 종료를 확인하고 마지막 확정 단계부터 복구한다. 이전 시도의 지연 응답은 거부한다. 동일 입력·목표·규칙·정책에 대해 자동 결과를 한 번만 게시한다. |

서비스 장애 시 RAG 출처 누락과 모델 장애를 구분한다. 모델이 없으면 검증된 고정 집계까지만 허용한다. Hub가 중단되면 새 입력을 기다리고 마지막 보고서의 기준 시각을 유지한다. 운영자 중지 시 예약과 분석만 중단하고 생산·수집은 유지한다.

### 폐쇄망 운영과 확장

- 서비스 재시작, 설정 변경, Git 쓰기 등 변경 작업은 인증·권한·명시적 승인·감사 기록을 요구한다. 설비 직접 제어, Safety 우회, 운영 Recipe 자동 변경과 무승인 생산 배포는 금지한다.
- 승인된 모델·의존성·정적 웹 파일·격리 이미지와 버전 목록을 번들로 반입한다. 서명·해시, 오프라인 최초 기동, 설정 백업, 이전 호환 조합으로 복구를 시험한다. 실제 주소와 토큰은 배포 환경에서 주입한다.
- 후속 Tool 후보는 `search_equipment_logs`, `query_alarms`, `get_cycle_times`, `get_inspection_results`다. Vision의 `find_similar_images`·`classify_defect`, 업무 지원의 `review_git_diff`·`draft_issue`·`create_report`는 별도 권한을 부여한다.

단계별 검수는 [개발 로드맵](DEVELOPMENT_ROADMAP.md)을 따른다.
