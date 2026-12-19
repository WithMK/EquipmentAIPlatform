# EquipmentRAG · Hermes 실행 관리

로컬 Python 서버 두 개를 플랫폼 실행기가 직접 시작하고 승인된 요청에 따라 교체한다. 기존 두 프로젝트의 소스는 수정하지 않는다. 기본 설정 off는 조회 전용이다. lab과 windows는 시험 워커 전용이다. 실제 Python 서버를 관리하려면 Windows에서도 **managed**를 선택한다.

## 설치 전 확인

- 개발 환경에서 EquipmentRAG 17e8b0d와 Hermes_equip 9dab966을 사용했다. 두 프로젝트와 프로젝트별 Python 실행 환경은 별도로 준비한다. 플랫폼 패키지는 .NET 런타임과 연결 모듈을 포함한다. Python, 모델, 인덱스, ContextManager 및 원본 프로젝트는 포함하지 않는다.
- 각 Python 환경에서 프로젝트의 의존성이 설치되어 있어야 한다. 격리 모드(-I)로 실행하므로 사용자 전용 패키지나 PYTHONPATH에 의존하지 않는다. 소스와 실행 파일, 설정, 데이터 폴더는 관리자와 지정 계정만 변경할 수 있게 보호한다. 승인자와 운영자는 웹만 사용한다.
- 기존 서비스 포트를 그대로 사용하려면 유지보수 시간에 업무를 마치고 원래 실행 방법으로 종료한다. 다른 프로세스가 포트를 점유하면 플랫폼은 연결을 인수하거나 종료하지 않는다. 시험은 별도 포트와 새 데이터 폴더로 시작한다.
- Hermes는 기존 DB의 작업공간 ID, 루트, 도메인이 일치해야 한다. 최초 시험 시 별도 DB를 사용한다. 원본 서버의 시작 로직은 이전에 중단된 작업을 정리할 수 있다. 전환 전에 DB와 작업공간을 백업한다. 기존 작업자 잠금을 임의로 삭제하지 않는다.
- 기본 검색 API와 로컬 단일 사용자 Web 구성을 지원한다. 업로드, 자료 감시, 전문가 실행 등 CLI 선택 기능은 켜지 않는다. 기존 운용 옵션이 다르면 먼저 별도 환경에서 적합성을 판단한다.

## 설정 예시

Platform.exe 옆 appsettings.json의 Platform 객체에 아래 값을 합친다. 경로와 주소는 현장 환경에 맞게 변경한다. 두 Python 실행 파일과 루트, 작업공간 폴더, DB 상위 폴더는 미리 준비한다. 웹과 실행기는 같은 설정과 로컬 DataDir을 사용한다.

```json
{
  "RecoveryDriver": "managed",
  "RecoveryRevision": "2",
  "DataDir": "D:/EquipmentAI/control",
  "RagOrigin": "http://127.0.0.1:8765",
  "RagRoot": "D:/EquipmentRAG",
  "RagPython": "D:/EquipmentRAG/.venv/Scripts/python.exe",
  "HermesOrigin": "http://127.0.0.1:8650",
  "HermesRoot": "D:/Hermes_equip",
  "HermesPython": "D:/Hermes_equip/.venv/Scripts/python.exe",
  "WorkspaceId": "local",
  "WorkspaceRoot": "D:/EquipmentAI/workspace",
  "HermesStateDb": "D:/EquipmentAI/state/ao.db",
  "ContextOrigin": "http://127.0.0.1:8999"
}
```

ContextOrigin은 기존 ContextManager 주소로 바꾼다. [AI Assistant](ASSISTANT.md)를 사용할 경우 실행 전 AO_API_KEY와 ContextModel도 설정한다. 플랫폼이 ContextManager를 시작하지 않는다. 두 서비스와 ContextManager는 같은 PC의 127.0.0.1 HTTP 주소만 허용한다. EquipmentRAG는 기본으로 config/config.yaml을 사용한다. [문서 검색](DOCUMENTS.md) 설정으로 RagLocalConfig를 true로 지정하면 config/config.local.yaml을 사용한다. 소스 또는 설정 변경 시 개정 번호도 올린다.

## 운영 순서

1. 신뢰하는 관리자가 managed 설정 후 PowerShell에서 `.\Platform.exe --issue operator`와 `.\Platform.exe --issue approver`를 각각 실행한다. 콘솔에 한 번 표시되는 키를 별도 담당자에게 나눠 전달한다. 시험 워커용 키는 통하지 않는다. 보관·회수 원칙은 [승인 관리 안내](RECOVERY.md)를 따른다.
2. 실행기 계정으로 `.\Platform.exe --executor`를 실행하고 다른 창에서 `.\Platform.exe`를 실행한다. 실행기에는 해당 Python 환경과 서비스 파일 접근 권한이 필요하다. Windows 서비스 제어 권한은 필요 없다. 실행기와 자식 프로세스, 로컬 DB, 관리자는 동일한 신뢰 경계에 있다.
3. 같은 PC에서 http://127.0.0.1:8780/ai/ 에 운영자 키로 로그인한다. **Control Center → 서비스 실행 관리 → EquipmentRAG**에서 시작을 요청한다. 승인자가 별도 세션에서 같은 서비스를 선택하고 요청 번호와 영향 범위를 검토한 뒤 승인하거나 반려한다. 성공을 확인하고 같은 방식으로 Hermes를 시작한다.
4. 재시작은 플랫폼이 직접 생성한 인스턴스가 유휴 상태일 때만 허용한다. 정상 서비스의 계획 재시작도 허용하므로 승인 즉시 연결이 끊길 수 있다. RAG의 처리 중인 HTTP 요청, Hermes의 요청과 대기·실행 작업을 확인한다. RAG 재시작은 Hermes의 이후 검색에도 영향을 주므로 별도 유지보수 시간에 수행한다. 서비스 간 일괄 정지는 없다.
5. 승인 기한은 5분이다. 실행 직전 상태와 권한을 재확인하고 기존 인스턴스가 신규 요청을 차단한 뒤 정상 종료해야 교체한다. 강제 종료와 자동 재시도는 없다. 새 인스턴스의 상태가 90초 안에 두 번 연속 확인되어야 성공한다. RAG는 API 버전과 응답, Hermes는 로컬 모드와 작업자 생존을 검사한다. 실제 모델 추론, 인덱스 품질과 검색 성공을 보장하지 않는다.
6. 승인자는 서비스별 **감사 이력**에서 요청 번호와 시간을 기준으로 조회한다. 키는 역할을 구분하며 사내 개인 인증은 지원하지 않는다. 키를 공유하거나 한 사람에게 두 역할을 부여하지 않는다.

## 장애와 복구

- 포트 점유, Hermes 작업자 잠금, 상태 신호 손실은 자동 재시작 사유가 아니다. 실행기 연결이 끊겨도 서버가 계속 실행될 수 있다. 새 실행기는 기존 프로세스를 인수하지 않는다. 현장에서 원래 프로세스와 작업 상태를 확인하고 정상 종료한 후 새 시작 승인을 받는다.
- 결과 불명인 경우 실제 상태와 감사를 대조한 후 웹과 실행기를 종료한다. 승인자가 `.\Platform.exe --reconcile 요청번호 rag` 또는 `.\Platform.exe --reconcile 요청번호 hermes`로 확인 내역을 기록한다. 이 절차는 재실행하지 않고 실패로 마감한다. 비활성화하려면 미결 요청과 서버 상태를 확인한 뒤 실행기를 끄고 off로 변경한다.
- GET /ai/api/v1/session의 managed_services가 대상 목록이다. 기존 /restarts 및 /audit 앞에 /managed/rag 또는 /managed/hermes를 붙이고 본문의 service_id도 일치시킨다. 각 서비스는 DataDir 아래 독립된 recovery.db와 상태 신호를 사용한다. 브라우저에서 실행 경로나 명령을 전달할 수 없다.
- 개발 회귀 시험은 Live 화면과 Release 백엔드 빌드 후 Linux에서 `python test/managed.py ../EquipmentRAG ../Hermes_equip`로 실행한다. 임시 포트와 작업공간에서 실제 서버를 구동한다. Windows 현장 계정, Python 가상환경, 잠금, 포트 재사용 및 재부팅 복구는 현장 인수 항목이다.
