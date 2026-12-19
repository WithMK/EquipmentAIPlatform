# Equipment AI Platform

**[Phase 3C · AI Assistant 설비 분석](apps/backend/QUESTIONS.md)** · analyst 키로 알람 순위, 직전 로그와 동작 시간 추이를 질문한다. DatasetHub 집계와 선택적 Hermes 문서 인용을 구분해 표시한다.

**[Phase 3B · DatasetHub 자동 수집](apps/backend/COLLECTION.md)** · 수집기가 날짜별 마감 자료를 읽고 전일·미완료분을 재점검한다. 포털에서 PC별 실패와 확정 개정을 확인한다.

**[Phase 3A · 설비 로그·알람 분석](apps/backend/ANALYSIS.md)** · analyst 전용 화면에서 DatasetHub 규격의 확정 파일을 읽고 알람별 원본 행과 동작 소요 시간을 확인한다. 합성 로그로 검증했으며 현장 표본과 마감 방식의 대조는 남아 있다.

**[AI Assistant · 대화 이력과 연속 질문](apps/backend/ASSISTANT.md)** · assistant 키로 로그인하면 포털에서 이전 대화를 열어 질문을 이어갈 수 있습니다. Hermes가 근거 검색과 ContextManager 호출을 담당합니다.

**[Phase 2 · 문서 검색과 인용 답변](apps/backend/DOCUMENTS.md)** · 전용 reader 키로 로그인하면 최신 활성 문서를 검색하고, 답변의 인용 번호에서 개정과 원문 발췌를 확인할 수 있습니다. 기존 서비스 제어 권한과 분리됩니다. [문서 API 명세](docs/phase2/openapi.yaml)

**[EquipmentRAG·Hermes 실행 관리](apps/backend/MANAGED.md)** · managed 모드는 운영자 요청과 별도 승인으로 로컬 Python 서버를 시작하거나 유휴 상태에서 재시작한다. 기본 off는 조회 전용이며 lab·windows는 시험 워커 전용이다.

설비 엔지니어가 사내 폐쇄망에서 기술 자료를 검색하고, 설비 로그를 분석하고, 결과의 근거를 확인하는 통합 플랫폼입니다.

**Phase 1A 실서비스 상태 조회**를 지원합니다. [백엔드 실행 안내](apps/backend/README.md)에 따라 EquipmentRAG와 Hermes Web의 상태를 로컬에서 확인합니다. Windows 통합 인증과 설비 연결은 아직 제공하지 않습니다.

**Phase 1B 서비스 실행 관리**는 [시험 워커 실행 안내](apps/backend/RECOVERY.md)에 따라 별도로 활성화합니다. 운영자 요청, 승인자 승인·반려, 시작·재시작 결과와 감사 이력을 확인할 수 있습니다. 기본 설정은 조회 전용입니다.

## 실제 상태 연결

.NET 10 SDK와 Node.js를 준비한 뒤 저장소 루트에서 실행합니다.

```sh
npm ci
npm run build:live
dotnet restore apps/backend --locked-mode
dotnet run --project apps/backend --no-restore -c Release
```

같은 PC에서 http://127.0.0.1:8780/ai/ 를 열고 콘솔에 표시된 viewer.key 파일의 내용을 입력합니다. 실서비스 화면은 백엔드가 중단돼도 모의 데이터로 전환하지 않습니다.

## 모의 화면 실행

Node.js 22.13 이상(24 권장)을 준비하고 저장소 루트에서 실행합니다.

```sh
npm ci
npm run dev
```

터미널에 표시되는 로컬 주소의 `/ai/`에서 시작합니다. 우측 상단 **모의 환경**에서 사용자 역할과 조회 장애를 변경할 수 있습니다. `npm run build`로 서버 배포 파일과 단일 HTML을 함께 생성합니다. [화면별 확인 방법과 테스트](apps/portal/README.md)를 참고하세요.

## 한 곳에서 사용하고, 각 프로젝트는 독립적으로 운영합니다

| 사용자가 하려는 일 | 담당 구성 요소 | 플랫폼의 역할 |
|---|---|---|
| 설비 코드와 과거 조치 이력을 근거로 질문하기 | [Hermes_equip](https://github.com/WithMK/Hermes_equip) · [EquipmentRAG](https://github.com/WithMK/EquipmentRAG) · 로컬 LLM | 포털에서 기존 업무 화면을 연결하고 인증과 접근 범위를 관리 |
| 전일 동작 지연을 찾아 LOT별로 비교하기 | [DatasetHub](https://github.com/WithMK/DatasetHub) · 신규 Analysis Agent | 완료된 데이터만 분석하고 검증한 수치와 원본 위치를 보고서로 제공 |
| 검사 이미지와 재검 이력 확인하기 | [EquipmentAIStudio](https://github.com/WithMK/EquipmentAIStudio) | 선택한 제품에서 분석을 요청하고 해당 검사 화면으로 복귀 |
| 서비스 장애 원인과 영향 확인하기 | 신규 Control Center | 상태·버전·오류·최근 정상 시각을 모아 표시하고 승인된 복구 지원 |

기존 저장소와 배포 단위를 유지합니다. **신규 기능은 이 저장소의 모듈로 추가**하고 독립 테스트와 선택적 활성화를 지원합니다. [TrimSW](https://github.com/WithMK/TrimSW)의 제어·모션·안전 기능은 연결 대상에서 제외합니다.

## 개발 순서

1. 포털과 Control Center에서 기존 서비스의 상태를 먼저 확인합니다.
2. Hermes의 업무 조율과 RAG 검색, ContextManager(C/M)와 로컬 추론의 연결을 검증합니다.
3. DatasetHub 수집 개발과 병행해 합성 로그로 분석 모듈을 시험합니다. 실제 데이터 전환 후 격리 실행과 검증을 통과한 범위에서 자율 분석을 활성화합니다.
4. Studio와 검사 맥락을 연결하고, 운영 검증 후 Vision 등 선택 기능을 확장합니다.

## 설계 문서 안내

[Phase 1 통합 포털과 Control Center 상세 설계](docs/phase1/README.md)에서 화면, 운영 권한, API 초안과 인수 시험을 확인할 수 있습니다.

- [프로젝트 간 공통 기준](docs/ECOSYSTEM_ARCHITECTURE.md)에서 데이터와 화면의 소유 범위를 확인합니다.
- [전체 아키텍처](docs/ARCHITECTURE.md)에서 포털·서비스·내부 모듈의 배치를 확인합니다.
- [서비스 연동](docs/SERVICE_INTEGRATION.md)에서 기존 계약과 신규 제안을 구분합니다.
- [개발 로드맵](docs/DEVELOPMENT_ROADMAP.md)에서 단계별 산출물과 완료 조건을 확인합니다.
- [의사결정 기록](docs/DESIGN_DECISIONS.md)에서 확정 방향과 미결정을 확인합니다.

Windows 폐쇄망에서 로컬 실행을 우선합니다. 저장소에는 합성 예제만 사용하고 사내 원본 코드·생산 로그·이미지·내부 주소·인증 정보는 올리지 않습니다.
