# AI Assistant · Hermes와 ContextManager

**[Phase 3C · AI Assistant 설비 분석](QUESTIONS.md)** · analyst 키로 알람 순위, 직전 로그와 동작 시간 추이를 질문한다. DatasetHub 집계와 선택적 Hermes 문서 인용을 구분해 표시한다.

포털의 **AI Assistant**에서 대화를 저장하고 이전 답변에 이어 질문할 수 있다. 플랫폼은 현재 대화의 최근 문답을 Hermes Web에 보낸다. Hermes가 질문에 따라 EquipmentRAG에서 근거를 검색하고 ContextManager를 통해 로컬 모델을 호출한다. 별도 문서 검색 화면은 기존 reader 키와 EquipmentRAG 직접 호출을 유지한다.

## 실행 준비

1. 사내망에 Hermes_equip Web과 ContextManager, 대상 모델 및 EquipmentRAG를 준비한다. Windows 배포 ZIP에는 플랫폼과 .NET 런타임이 들어 있다. Python 환경, 원본 서버, 모델과 문서 색인은 별도다.
2. 신뢰하는 관리자가 환경 변수 AO_API_KEY를 플랫폼 웹과 Hermes Web에 동일하게 설정한다. 충분히 긴 임의 키를 사용한다. 공백이 없는 ASCII 16자 이상이 필요하다. managed 모드에서는 실행기가 이 값을 Hermes에 전달하므로 실행기에도 같은 값을 설정한다. ContextManager가 인증을 요구하면 CONTEXT_MANAGER_API_KEY를 Hermes에 설정한다. managed 모드에서는 실행기 환경에 설정한다. 서비스 키를 브라우저에 입력하거나 설정 파일·로그·저장소에 기록하지 않는다.
3. Platform.exe 옆 appsettings.json의 Platform 항목에 현장 값을 적용한다. 아래는 예시다.

```json
{
  "HermesOrigin": "http://127.0.0.1:8650",
  "WorkspaceId": "local",
  "AssistantModel": "ao/equipment/local",
  "ContextOrigin": "http://127.0.0.1:8091",
  "ContextModel": "local-chat",
  "AssistantTimeoutSeconds": 180
}
```

- AssistantModel은 Hermes의 인증된 GET /v1/models에서 확인한 A/O 모델 ID다. 빈 값이면 ao/equipment/{WorkspaceId}를 사용한다. WorkspaceId의 기본값은 local이다. 프로젝트를 한정할 때는 Hermes에 등록된 ao/equipment/{workspace}/project/{id}를 선택한다. 보고서 생성 모델은 허용하지 않는다.
- ContextModel은 ContextManager가 받는 실모델 ID다. [managed 실행](MANAGED.md)에서는 ContextOrigin과 ContextModel을 Hermes CLI 인수로 전달한다. 빈 ContextModel은 해당 Hermes 버전의 기본값을 사용한다. managed 모드는 같은 PC의 127.0.0.1 HTTP 주소를 사용한다.
- 이미 실행 중인 Hermes를 사용한다면 RecoveryDriver는 off로 두고 Hermes의 --context-manager-base-url, --context-model, --workspace-id 설정을 확인한다. 이 경우 실제 모델과 주소는 별도 Hermes 설정이 결정한다. ContextManager의 POST /v1/chat/completions는 messages, model, session_id, stream=false, temperature, max_tokens를 받아야 한다.
- 환경 변수나 설정 변경은 해당 프로세스를 다시 시작한 뒤 적용된다. AO_API_KEY 없이 시작한 Hermes는 채팅 API를 등록하지 않는다. 상태 조회 성공만으로 채팅 가능 여부를 판정할 수 없다.

4. 승인된 PC의 플랫폼 폴더에서 관리자가 별도 대화 키를 발급한다. 기존 플랫폼과 같은 DataDir을 사용한다. 키는 최초 발급 콘솔에서 한 번 표시된다.

```powershell
.\Platform.exe --issue assistant
.\Platform.exe
```

5. 같은 PC에서 http://127.0.0.1:8780/ai/ 에 assistant 키로 로그인한다. /ai/assistant에서 새 대화를 시작한다. Enter로 전송하고 Shift + Enter로 줄바꿈한다. 왼쪽 이력에서 다른 대화를 열거나 휴지통 버튼으로 선택한 대화를 삭제한다. 서비스 상태 조회, 문서 전용 키와 운영자·승인자 키에는 대화 접근 권한이 없다.

## 대화 범위와 보관

- 현장에서는 단일 사용자별로 DataDir, 브라우저 계정과 Hermes 작업공간을 분리한다. assistant 키는 해당 대화 전체를 열람하는 역할 키이며 개인별 사내 인증은 제공하지 않는다. Hermes의 작업공간과 지식 접근 범위는 관리자가 확인한다. 문서 검색 전용 DocumentProject 필터는 Hermes에 적용되지 않는다.
- 질문, 답변, 시각, 상태, 근거 표기와 작업 ID를 DataDir/assistant.db에 평문 SQLite로 저장한다. OS 접근 권한과 백업·보관 정책을 적용한다. 대화 키와 Hermes 주소, A/O 모델, 플랫폼의 ContextOrigin 및 ContextModel 설정이 이력을 구분한다. 키 재발급 또는 이 설정 변경 시 이전 이력이 보이지 않는다. 기존 데이터는 물리적으로 삭제되지 않는다.
- 대화 삭제는 현재 플랫폼의 해당 이력만 지운다. Hermes 작업 DB, ContextManager의 세션·로그, 백업은 각각의 보존 정책을 따른다. 삭제 전에 범위를 확인한다.
- 한 대화는 최대 100회, 질문은 최대 3,000자다. 전송할 때 최근 성공 문답 최대 10쌍을 시간순으로 담는다. 이전 문답 30,000자와 요청 본문 64,000바이트를 넘지 않도록 오래된 쌍부터 제외한다. 매우 긴 답변은 다음 질문의 문맥에서 빠질 수 있다. 화면에 실제로 보낸 문답 수를 표시한다.
- Hermes가 요청별로 독립된 ContextManager 세션을 만든다. 이전 문답을 중복 누적하지 않으며 프로젝트의 과거 작업 기억을 자동으로 합치지 않는다. 대화는 검색 근거가 아니다. 현재 질문의 근거와 작업 번호는 각 답변 아래에서 확인한다. 일반 대화는 근거 없이 답변할 수 있고 설비 질문은 검색 결과가 없으면 모델 호출 없이 종료될 수 있다.
- 동시 전송과 오래된 버전은 거절한다. 한 번 요청한 질문은 네트워크 단절 뒤 자동 재전송하지 않는다. 화면을 떠났다가 돌아와 처리 결과를 확인할 수 있다. 플랫폼이 중단되면 미완료 질문은 재기동 후 INTERRUPTED로 표시된다. 생성 실패·시간 초과는 다음 질문에 전달하지 않는다. 제한 시간은 1~600초다. 제한을 넘겨도 Hermes 작업은 계속될 수 있으므로 다시 전송하기 전에 작업 기록을 확인한다.

## API 및 시험

동일 출처 /ai/api/v1에서 project_id=local과 assistant Bearer 키를 사용한다. POST에는 Origin과 /session 응답의 csrf_token을 X-CSRF-Token에 담는다.

| 경로 | 기능 |
|---|---|
| GET /assistant/chats | 최근 갱신 순 이력 |
| GET /assistant/chats/{id} | 저장된 질문·답변, 상태 및 현재 version |
| POST /assistant/chats/{id}/turns | question과 version을 전송한다. 최초 요청은 새 UUID의 하이픈 없는 32자리와 version 0을 사용한다. |
| POST /assistant/chats/{id}/delete | 최신 version을 확인한 후 플랫폼 대화를 삭제한다. |

클라이언트가 이전 문답이나 시스템 지시문, 모델 주소, 도구 권한을 지정할 수 없다. 처리 결과는 마지막 turns 항목의 status를 확인한다. 성공은 ok, 근거 없음은 empty, 처리 중은 sending이다. SETUP은 키와 모델 설정, UPSTREAM은 Hermes 작업 로그와 ContextManager 연결을 확인한다.

Live 및 Release 빌드 후 저장소에서 아래 명령으로 시험한다. --ui에는 Python Playwright와 Chromium이 필요하다. CHROMIUM_PATH로 설치된 브라우저를 지정할 수 있다.

```sh
python test/assistant.py ../Hermes_equip --ui
python test/assistant.py ../Hermes_equip --adapter
```

Hermes_equip 9dab966 원본 Web과 실제 A/O 작업 처리 경로에 로컬 시험용 ContextManager·EquipmentRAG HTTP 응답을 연결했다. 개발 환경에서 대화 복원, 연속 질문, 세션 분리, 이력 한도와 인증을 검증했다. 사내 ContextManager 서버와 실제 모델의 추론, 요약과 토큰 정책, Windows 설치는 현장 인수 항목이다.
