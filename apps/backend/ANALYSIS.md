# Phase 3 · DatasetHub 로그·알람 분석

[DatasetHub 입력 규격](https://github.com/WithMK/DatasetHub/blob/8cc65fa/docs/standard-log-input.md)의 SEM_LOG 2.0 파일을 분석한다. 자동 수집은 [Phase 3B 연결 안내](COLLECTION.md)를 참고한다. 아래 snapshot.json은 플랫폼에서 정의한 교환 형식이다. 포털 자체는 설비 PC 직접 접근, 예약 수집, 제어, 원인 추정, 모델 전송을 하지 않는다. 승인된 현장 표본으로 알람 규칙·실행 키·시각·건수를 대조한 뒤 운영에 적용한다.

## Windows x64 패키지로 시험

압축 해제 폴더에서 PowerShell을 연다. 아래 예제는 기존 키와 분리된 시험용 데이터 폴더를 사용한다. 키는 발급 시 한 번 출력되며 재발급하면 이전 키가 만료된다.

~~~powershell
$env:Platform__DataDir = Join-Path $env:LOCALAPPDATA 'EquipmentAIPlatform-Phase3-Demo'
$env:Platform__HubRoot = (Resolve-Path .\demo-hub).Path
$env:Platform__HubMachines__0 = 'TRIM_DEMO_001'
.\Platform.exe --issue analyst
.\Platform.exe
~~~

같은 PC에서 http://127.0.0.1:8780/ai/ 를 열고 발급한 키로 로그인한다. 합성 설비 한 대, PC 두 대, 정상 로그 27행, 발생 알람 6건, 코드 3종이 보인다. E-024를 누르면 소스 위치와 이전 사례가 표시된다. 2026-05-12 08시 10분을 기준으로 분석을 적용하면 Align 중앙값이 1,500ms에서 3,500ms로 변한다. 원본 오류 1행과 짝 없는 실행 1건은 의도한 시험 데이터다. 콘솔을 종료하고 PowerShell 창을 닫으면 예제 환경 변수 설정이 해제된다.

## 현장 입력 준비

1. appsettings.json의 Platform.HubRoot에 신뢰하는 로컬 절대 경로를, HubMachines에 허용할 설비 ID 배열을 넣는다. 기본은 미설정이며 예제로 전환하지 않는다. 포털의 정적 파일 경로 밖에 두고 플랫폼 계정에는 읽기 권한만 부여한다. 링크·네트워크 경로를 사용하지 않는다. 분석자는 허용 목록 전체의 원문을 볼 수 있으므로 접근 범위가 다르면 인스턴스와 DataDir을 분리한다.
2. 원본 확정 담당자가 새 폴더에 승인한 로그와 metadata.json을 준비한다. 아래 예제의 각 file_id에 대응하는 f001.log 등이 필요하다. 수집 완료 여부와 파일 목록은 담당자가 검증해야 한다. 해시는 수집자의 신원을 인증하지 않는다.
3. Python 3.10 이상에서 저장소의 scripts/hub_export.py 또는 패키지의 hub_export.py를 사용한다. 예를 들어 `python hub_export.py --metadata D:\approved\metadata.json D:\HubExports\lot01-r1`을 실행한다. 출력 폴더는 새로 만들어야 한다. 지정 파일만 복사하고 SHA-256과 물리 행 수를 채워 마지막에 snapshot.json을 게시한다. 기존 해시와 행 수가 있으면 검증한다. 완성본이 있으면 Python은 필요 없다.
4. HubRoot 바로 아래의 개정별 폴더에 snapshot.json과 로그를 보존한다. 늦게 도착한 자료는 새 폴더에서 revision을 올리고 previous에 이전 스냅샷 ID(대문자 SHA-256)를 기록한다. 포털에서 목록을 새로고침하고 개정을 선택한다. 운영용 DataDir에서 analyst 키를 별도 발급하고 로그·키·내보내기 파일은 저장소에 올리지 않는다.

~~~json
{
  "schema": 1, "machine": "TRIM_001", "revision": 1, "synthetic": false,
  "time_zone": "Asia/Seoul", "start": "2026-05-12 08:00:00.000",
  "end": "2026-05-12 08:20:00.000", "collected_at": "2026-05-12 08:20:20.000",
  "complete_through": "2026-05-12 08:20:00.000", "complete": true,
  "required_pcs": ["CTRL01"], "missing": [], "deployment": "3.1",
  "alarm_type": "Alarm", "alarm_status": "Raised", "execution_rule": "none",
  "files": [{"file_id": "f001", "pc": "CTRL01", "revision": 1}],
  "references": []
}
~~~

- 시각은 명시한 현장 시간대의 밀리초 단위다. 일광 절약 시간 변환은 하지 않는다. 시작 포함, 종료 제외다. complete가 거짓이거나 missing에 누락 구간 설명이 있거나 필수 PC 파일이 없거나 complete_through가 종료 전이면 대기한다. 수집자 선언과 파일 검증을 함께 사용한다. 목록의 완료 표시는 수집 선언이며 해시·행 수는 분석 요청마다 검증한다.
- 설비·PC·파일 ID는 영문 숫자와 밑줄, 하이픈 1~80자다. UTF-8(BOM 선택), 첫 줄 SEM_LOG_Version=2.0과 첫 두 줄 내 정확한 컬럼명 헤더를 선택적으로 허용한다. 탭 11열, 빈 필드, 1부터 시작하는 물리 행 번호를 유지한다. 다른 설비, 중복 파일, 해시·행 수 불일치는 분석을 막는다. 개별 형식 오류는 사유와 예시 위치를 반환한다.
- OperationStatus가 Event이고 LogType과 Status가 지정값과 일치할 때 OperationName을 알람 코드로 센다. 발생 행 수이며 장애 사건 수와 다를 수 있다. references에는 alarm, deployment, code, action 문자열을 담는다. 동일 알람과 배포 버전의 등록 자료만 표시한다. 외부 코드 저장소나 RAG를 자동 검색하지 않는다.
- execution_rule이 none이면 시간 계산을 보류한다. exec-id-v1은 Data 전체가 ExecId=A1 형태이고 ID가 PC별로 고유한 경우에만 쓴다. Start와 End 한 쌍의 동작·Scope·Recipe·LOT·제품이 일치해야 한다. 중복, 역전, 미완성, 필터나 비교 경계를 가로지르는 실행은 제외한다. 같은 설비·배포 안에서 PC·Recipe·Scope·동작별 중앙값과 p95(오름차순에서 0.95 × 표본 수를 올림한 순위)를 계산한다. 기준 중앙값이 0이거나 표본이 없으면 증감률을 표시하지 않는다.
- 단일 사용자용으로 한 번에 한 요청을 분석한다. 허용 스냅샷 최대 5,000개(페이지당 200개), 개별 목록 256 KiB, 스냅샷당 500파일·32 MiB·10만 행, 행당 16,384자까지다. 큰 자료는 닫힌 실행 단위로 나눈다. 스키마 오류가 있는 목록은 수정·격리 후 다시 조회한다.

## API와 검증

기본 경로는 /ai/api/v1 이다. analyst의 Bearer 키와 project_id=local이 필요하다. GET /analysis/snapshots는 허용된 개정과 수집 상태를 반환한다. POST /analysis/report는 같은 Origin과 GET /session의 csrf_token을 X-CSRF-Token 헤더에 넣고 8 KiB 이내 JSON으로 호출한다.

~~~json
{"snapshot":"목록에서 받은 id","alarms_only":true,"page":0,"compare_at":"2026-05-12 08:10:00.000"}
~~~

선택 필드 from, to, pc, exclude_lot은 전체 분석 범위를 바꾼다. code와 alarms_only는 발생 이력만 좁힌다. 페이지당 20건이며 focus는 현재 페이지의 file_id:행 번호다. 기본은 최신 행이다. 선택한 PC의 전후 60초에서 최대 21행, 상위 알람 10종, 표본 수 상위 200개 동작 그룹, 오류 사유별 최대 5개 예시를 제공한다. 요청마다 스냅샷을 다시 읽는다. 결과를 서버에 저장하지 않는다.

저장소에서 `npm run build:live`, `dotnet build apps/backend -c Release`, `python test/analysis.py` 순서로 검증한다. 브라우저 시험은 Python Playwright와 Chromium 설치 후 --ui를 추가한다. 합성 예제는 `python scripts/hub_export.py --demo demo-hub/sample`로 생성한다.
