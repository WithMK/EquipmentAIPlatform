# Phase 3B · 자동 수집과 포털 연결

[DatasetHub 수집기](https://github.com/WithMK/DatasetHub)와 포털은 개별 프로세스로 실행한다. 설비 공유는 수집기만 읽고 포털은 수집 서버의 로컬 exports 폴더에서 확정된 분석본과 상태를 읽는다. 설비 제어, 원본 변경, AI 서버로의 로그 전송은 수행하지 않는다.

## Windows 패키지에서 시험

새 PowerShell 창에서 압축을 푼 폴더로 이동해 `.\collection-demo.ps1`을 실행한다. 패키지의 합성 로그 두 개를 새 로컬 시험 폴더에 복사하고 수집기를 하루 범위로 실행한 뒤 포털을 시작한다. 콘솔에 출력된 analyst 키로 http://127.0.0.1:8780/ai/ 에 로그인한다. 포트 8780을 사용하는 기존 포털과 동시에 실행하지 않는다. 실행 정책은 사내 규정을 따른다.

TRIM_DEMO_001의 20260512 게시 완료, 유효 로그 27개와 발생 알람 6개를 확인한다. Ctrl+C로 종료하고 창을 닫는다. 시험 폴더는 콘솔에 표시한 위치에 남는다. Windows 현장 설치나 서비스 등록은 자동 수행하지 않는다.

## 현장 적용

1. collector 폴더의 sem-collector.md를 읽고 sem.example.json을 sem.local.json으로 복사한다. 일자별 closed.json은 발행자가 모든 로그를 닫은 뒤 게시하는 마감 계약이다. 현장에서 같은 의미의 확정 신호가 없으면 마감 폴더를 따로 준비한다. 운영 PC가 쓰는 파일에 임의로 마감 표시를 추가하지 않는다.
2. 공유를 읽을 수 있는 수집 계정에서 대상 PC, 기간, 배포 버전, 알람 판정값을 등록한다. 예제의 비활성 상태를 변경하기 전 수집 시작일과 저장 공간을 확인한다. 수집기 폴더에서 `.\DatasetHub.exe .\sem.local.json --range 20260512 20260512`의 날짜를 실제 승인된 과거 하루로 바꾸어 시험한다.
3. 수집기 storage가 D:\DatasetHub라면 Platform.exe 옆 appsettings.json의 Platform.HubRoot를 D:\DatasetHub\exports로 설정한다. JSON에서는 역슬래시를 두 번 쓴다. HubMachines에는 허용할 설비 ID 배열을 지정한다. 포털 계정은 exports에 읽기 권한만 필요하다. 기본값은 미연결이다.
4. 포털 폴더에서 `.\Platform.exe --issue analyst`로 전용 키를 발급하고 같은 계정 및 DataDir로 `.\Platform.exe`를 실행한다. 기존 키를 다시 발급하면 이전 키는 만료된다. 원본 수량·알람 코드·시각·원본 행을 대조한다. 수집기 state.db의 files에서 File ID를 조회하면 원본 PC와 날짜 하위 경로를 찾을 수 있다.
5. 승인된 수집기 설정으로 `.\DatasetHub.exe .\sem.local.json --watch 02:00`을 실행하면 즉시 한 번 수집하고 한국 시각 매일 02시에 미완료분과 최근 날짜를 다시 확인한다. 재부팅 후 예약은 Windows 작업 스케줄러와 --daily로 대체할 수 있다. 설비당 하루 32 MiB, 10만 행, 500파일 이내에서 사용한다.

## 조회와 장애 대응

로그·알람 분석 화면에서 목록 새로고침을 누르면 최신 수집 기록과 개정 목록을 다시 읽는다. 화면의 날짜는 수집 대상일이고 확인 시간은 마지막 작업 시각이다. 설비별 최대 20개 기록에 미완료 건을 우선 표시한다. 상태 파일은 프로세스의 실시간 생존 확인을 대신하지 않는다. 미완료가 있으면 PC별 사유와 시도 횟수를 확인하고, 이전에 게시한 정상 개정과 구분한다. 상태 파일이 깨져도 확정된 분석은 가능하다.

기존 GET /ai/api/v1/analysis/snapshots?project_id=local 응답에 collection과 total을 추가했다. page는 0부터 시작하고 한 페이지에 200개를 반환한다. 허용 목록 기준 최대 5,000개까지 조회한다. 한도 도달 전에 별도 보관 계획을 세운다. 수동 내보내기 전용 폴더는 collection이 null이다. 설정 경로와 자격 증명은 API로 전달하지 않는다.

## 통합 검증

두 저장소에서 .NET 10 Release 빌드를 준비한다. 포털은 먼저 npm run build:live를 실행한다. Python Playwright 및 Chromium 설치 후 `python test/collection.py ../DatasetHub`로 독립 수집기부터 API와 화면까지 확인한다. 실제 SMB 계정, 운영 로그, 마감 방식, 윈도우 실행과 부하 시험은 배포 전 별도로 검증한다.
