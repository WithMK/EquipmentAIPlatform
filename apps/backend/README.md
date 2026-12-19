# 로컬 포털 · 문서 검색과 서비스 관리

**[Phase 3C · AI Assistant 설비 분석](QUESTIONS.md)** · analyst 키로 알람 순위, 직전 로그와 동작 시간 추이를 질문한다. DatasetHub 집계와 선택적 Hermes 문서 인용을 구분해 표시한다.

**[Phase 3B · DatasetHub 자동 수집](COLLECTION.md)** · 수집기가 날짜별 마감 자료를 읽고 전일·미완료분을 재점검한다. 포털에서 PC별 실패와 확정 개정을 확인한다.

**[Phase 3A · 설비 로그·알람 분석](ANALYSIS.md)** · analyst 전용 화면에서 DatasetHub 규격의 확정 파일을 읽고 알람별 원본 행과 동작 소요 시간을 확인한다. 합성 로그로 검증했으며 현장 표본과 마감 방식의 대조는 남아 있다.

**[AI Assistant · 대화 이력과 연속 질문](ASSISTANT.md)** · assistant 키로 로그인하면 포털에서 이전 대화를 열어 질문을 이어갈 수 있습니다. Hermes가 근거 검색과 ContextManager 호출을 담당합니다.

**[Phase 2 · 문서 검색과 인용 답변](DOCUMENTS.md)** · 전용 reader 키로 로그인하면 최신 활성 문서를 검색하고, 답변의 인용 번호에서 개정과 원문 발췌를 확인할 수 있습니다. 기존 서비스 제어 권한과 분리됩니다.

**[EquipmentRAG·Hermes 실행 관리](MANAGED.md)** · managed 모드는 운영자 요청과 별도 승인으로 로컬 Python 서버를 시작하거나 유휴 상태에서 재시작한다. 기본 off는 조회 전용이며 lab·windows는 시험 워커 전용이다.

기본 동작은 1A 조회 전용이다. [1B 시험 워커 시작·재시작과 승인 관리](RECOVERY.md)는 별도 설정과 실행기가 필요하다.

Windows x64 로컬 단일 사용자 시험용이다. 기본 상태 조회는 두 서비스의 GET /health만 주기적으로 읽는다. 모델·인덱스·생산 로그를 읽거나, 서비스를 대신 시작·재시작하지 않는다.

## Windows 패키지 사용법

1. 압축을 로컬 폴더에 모두 풀고 기존 EquipmentRAG와 Hermes_equip Web을 실행한다. 두 서비스는 이 패키지에 포함되지 않는다. 먼저 플랫폼만 실행해도 미연결 상태를 확인할 수 있다.
2. 기본 포트가 다르면 실행 전에 Platform.exe 옆 appsettings.json의 Platform 항목을 수정한다. 실행 폴더와 데이터 폴더에 대한 쓰기 권한은 신뢰하는 사용자로 한정한다.
3. Platform.exe를 실행하고 같은 PC 브라우저에서 http://127.0.0.1:8780/ai/ 를 연다. 콘솔 창을 닫으면 점검도 중지된다.
4. 파일 탐색기 주소창에 `%LOCALAPPDATA%\EquipmentAIPlatform`을 넣는다. 최초 실행이 생성한 viewer.key를 메모장으로 열어 조회 키를 입력한다. 다른 계정이나 별도 DataDir 사용 시 콘솔의 경로를 따른다. 조회 키는 공유하거나 이슈·로그에 첨부하지 않는다.
5. 서비스 현황에서 점검 대상 두 개를 확인한다. 이름을 누르면 최근 상태 변경 20건이 보인다. 다시 읽기는 서버에 저장된 결과만 읽는다. 로그아웃하거나 페이지를 새로 열면 조회 키를 다시 입력한다.

| 설정 | 기본값 | 의미 |
|---|---|---|
| Port | 8780 | 플랫폼은 127.0.0.1에서만 수신한다. |
| HermesOrigin | http://127.0.0.1:8650 | Hermes Web과 같은 PC에서만 사용한다. |
| RagOrigin | http://127.0.0.1:8765 | 다른 PC의 RAG는 인증서 검증이 가능한 승인된 HTTPS 주소만 지정한다. |
| IntervalSeconds | 15 | 2~3600초. 각 대상마다 직전 점검이 끝난 뒤 다음 주기에 실행한다. |
| TimeoutSeconds | 3 | 1~30초이며 점검 주기보다 짧게 설정한다. |
| DataDir | 사용자 로컬 앱 데이터 아래 EquipmentAIPlatform | viewer.key와 status.db를 보관한다. 공유 폴더나 웹 공개 경로를 사용하지 않는다. |

설정은 시작 시 읽으며 환경 변수 이름은 예를 들어 `Platform__RagOrigin`이다. 주소에는 포트까지 입력한다. 경로, 계정, 토큰, 쿼리, 리다이렉트는 허용하지 않는다. 두 서비스에 플랫폼 조회 키를 전달하지 않는다. 응답 본문은 최대 16 KiB로 제한한다. HTTP 프록시를 사용하지 않는다.

## 판정과 복구

- **Hermes**는 local-single-user 모드와 worker_alive 논리값을 검사한다. false면 서버가 응답해도 준비 실패다. 정상은 작업 스레드 범위에 한정된다.
- **EquipmentRAG**는 서비스명과 v1 계약을 확인하고 release_version을 표시한다. 응답 확인은 검색 준비 미확인을 뜻한다. 별도 검색이나 모델 로딩을 유발하지 않는다.
- 미연결이면 해당 서버 프로세스와 포트, 시간 제한을 확인한다. 준비 미확인 또는 권한 오류를 서비스 중단으로 취급하지 않는다. 점검 결과가 3주기를 초과하면 갱신 지연을 표시한다. 한 서비스 장애는 다른 쪽 점검을 막지 않는다.
- 새로고침 없이 30초마다 보이는 탭의 결과를 갱신한다. 플랫폼 API가 끊기면 오류를 표시하고 모의 데이터로 대체하지 않는다. API 복구 후 다시 읽기를 누르거나 다음 갱신을 기다린다.
- SQLite에 대상별 최근 성공과 상태·사유·버전 전환을 기록하고 30일 지난 이력을 정리한다. 대상 주소를 바꾸면 이전 대상의 이력을 초기화한다. 운영 전에는 DB와 설정을 백업한다. 원본 URL을 포함하는 DB와 키를 배포물에 재포함하지 않는다.

## 접근 범위

로컬 조회 키는 임의 생성한 256비트 값이다. 사용자는 `local` 프로젝트의 읽기 전용 권한만 갖는다. 브라우저는 메모리의 키를 Authorization Bearer 헤더로만 보내며 저장소·URL에는 넣지 않는다. 로그아웃은 화면의 키를 지운다. 키 교체는 서버 종료 후 기존 키 파일을 보호된 경로로 이동하고 다시 실행한다. Windows 서비스 계정으로 실행할 경우 해당 계정의 DataDir과 조회자의 키 읽기 권한을 별도로 관리한다.

동일 출처 /ai/api/v1 하위에서 GET /session, /services, /services/{id}, /work를 지원한다. /session 외에는 project_id=local이 필요하다. ID는 rag, hermes다. 기본 설정에서 로그·감사 조회는 거부하며 재시작 API는 등록하지 않는다. 공용 PC·원격 사용자용 Windows 통합 인증, 사내 SSO, 원본 서비스 로그 접근은 이 빌드의 범위 밖이다. 로컬 HTTP 주소를 네트워크에 공개하지 않는다.

## 소스에서 실행

.NET 10 SDK, Node.js 22.13 이상과 패키지 공급원이 있는 개발 PC에서 저장소 루트 기준으로 실행한다.

```sh
npm ci
npm run build:live
dotnet restore apps/backend --locked-mode
dotnet build apps/backend -c Release --no-restore
dotnet apps/backend/bin/Release/net10.0/Platform.dll
```

개발용 `npm run dev`와 `npm run build`는 기존 Mock 화면이다. 실서비스 빌드는 별도 진입점을 사용한다. Windows x64 자체 포함 배포 시 아래 명령을 사용한다. 배포 전 승인된 런타임 패치와 라이선스·파일 해시를 확인한다.

```sh
dotnet publish apps/backend -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:NuGetLockFilePath=publish.lock.json -o dist/win-x64
```

## 회귀 및 실서비스 연동 시험

위 빌드 후 Python 3.11 이상으로 실행한다. 두 번째 명령은 인접한 원본 저장소와 해당 API 실행에 필요한 Python 의존성이 필요하다. 경로는 실제 체크아웃 위치에 맞춘다.

```sh
python test/backend.py
python test/backend.py --rag ../EquipmentRAG --hermes ../Hermes_equip
```

테스트가 임시 포트와 임시 DB로 직접 생성한 프로세스만 중단·복구한다. 기존 운영 인스턴스는 건드리지 않는다. 첫 번째 명령은 작업 스레드 실패, 잘못된 응답, 권한 거부, 리다이렉트와 시간 초과를 시험한다. 두 번째 명령은 원본 API 서버의 생존 상태, 한 서비스 중단 시 다른 서비스의 지속 동작, 재연결과 DB 보존을 검사한다. 실제 질의는 보내지 않는다.

개발 환경에서 확인한 조합은 EquipmentRAG 17e8b0d (응답 버전 0.3.0-rc.4)와 Hermes_equip 9dab966이다. Linux에서 테스트하고 Windows x64 패키지를 교차 빌드했다. 실제 사내 PC의 포트, 승인된 서비스 버전, 키 접근 권한, 재부팅 및 폐쇄망 설치는 현장 검증 대상으로 남는다.
