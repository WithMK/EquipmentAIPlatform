import { useEffect, useState, useRef } from 'react'
import {
  MessageSquare,
  Plus,
  Send,
  Bot,
  Trash2,
  History,
  BookOpen,
  RefreshCw,
} from 'lucide-react'
import './assistant.css'

type Summary = { id: string; title: string; updated: string }
type Turn = {
  question: string
  answer: string | null
  status: string
  task_id: string | null
  context_pairs: number
  evidence: { id: string; type: string; label: string }[] | null
}
type Chat = { id: string; version: number; turns: Turn[] }
const errors: Record<string, string> = {
  empty: '질문을 뒷받침하는 승인된 근거를 찾지 못했습니다.',
  SETUP: 'Hermes의 AO_API_KEY와 AssistantModel 설정을 확인하세요.',
  INTERRUPTED:
    '플랫폼이 중단되었습니다. 다시 질문하기 전에 Hermes 작업 기록을 확인하세요.',
  TIMEOUT: '응답 시간이 초과됐습니다. Hermes에서 처리가 계속될 수 있습니다.',
  BUSY: '다른 요청을 처리 중입니다. 잠시 후 이력을 새로고침하세요.',
  STALE: '다른 화면에서 대화가 변경됐습니다. 이력을 새로고침하세요.',
  FULL: '이 대화는 100회에 도달했습니다. 새 대화를 열어 주세요.',
  UPSTREAM:
    'Hermes에서 처리하지 못했습니다. ContextManager와 지식 검색 상태를 확인하세요.',
  QUEUE_FULL: 'Hermes 대기열이 가득 찼습니다.',
  SCOPE_MISMATCH: '승인된 설비와 자료 범위를 확인할 수 없어 요청을 보류했습니다.',
  UNAVAILABLE: 'Hermes에 연결하지 못했습니다. 서비스 현황을 확인하세요.',
  INVALID_RESPONSE: 'Hermes 응답 형식을 확인하세요.',
}
const newChat = (): Chat => ({
  id: crypto.randomUUID().replaceAll('-', ''),
  version: 0,
  turns: [],
})
function problem(code: string) {
  return Object.hasOwn(errors, code)
    ? errors[code]
    : '요청 결과를 확인할 수 없습니다. 이력을 새로고침하세요.'
}

export function Assistant({
  token,
  csrf,
  expire,
}: {
  token: string
  csrf: string | null
  expire: () => void
}) {
  const [items, setItems] = useState<Summary[]>([])
  const [chat, setChat] = useState(newChat)
  const [draft, setDraft] = useState('')
  const [busy, setBusy] = useState(true)
  const [pending, setPending] = useState('')
  const [error, setError] = useState('')
  const [confirm, setConfirm] = useState(false)
  const [ctrl] = useState(() => new AbortController())
  const bottom = useRef<HTMLDivElement>(null)
  const waiting = chat.turns.at(-1)?.status === 'sending'
  const locked = busy || waiting
  async function call<T>(path: string, body?: object): Promise<T> {
    const res = await fetch(
      '/ai/api/v1/assistant/chats' + path + '?project_id=local',
      {
        headers: {
          Authorization: 'Bearer ' + token,
          'X-CSRF-Token': csrf ?? '',
          'Content-Type': 'application/json',
        },
        signal: ctrl.signal,
        cache: 'no-store',
        redirect: 'error',
        method: body ? 'POST' : 'GET',
        body: body ? JSON.stringify(body) : undefined,
      },
    )
    if (ctrl.signal.aborted) throw Error()
    if (res.status === 401 || res.status === 403) expire()
    const data = await res.json()
    if (!res.ok) throw Error(data.code)
    return data
  }
  async function load(id?: string) {
    setBusy(true)
    setConfirm(false)
    setError('')
    try {
      const list = await call<{ items: Summary[] }>('')
      setItems(list.items)
      const selected = list.items.find((c) => c.id === id) ?? list.items[0]
      const next = selected ? await call<Chat>('/' + selected.id) : newChat()
      if (chat.id !== next.id) setDraft('')
      setChat(next)
    } catch (e) {
      setError(problem((e as Error).message))
    } finally {
      setBusy(false)
    }
  }
  useEffect(() => {
    load()
    return () => ctrl.abort()
  }, [])
  useEffect(() => {
    if (!waiting || busy || error) return
    const timer = setTimeout(() => load(chat.id), 2500)
    return () => clearTimeout(timer)
  }, [chat, busy, error])
  useEffect(() => {
    const el = bottom.current
    if (el) el.scrollTop = el.scrollHeight
  }, [chat, pending])
  async function send() {
    const question = draft.trim()
    if (!question || locked || confirm || error) return
    setBusy(true)
    setPending(question)
    setDraft('')
    try {
      const next = await call<Chat>('/' + chat.id + '/turns', {
        version: chat.version,
        question,
      })
      setChat(next)
      setItems([
        {
          id: next.id,
          title: next.turns[0].question.slice(0, 44),
          updated: new Date().toISOString(),
        },
        ...items.filter((i) => i.id !== next.id),
      ])
    } catch (e) {
      setDraft(question)
      setError(problem((e as Error).message))
    } finally {
      setBusy(false)
      setPending('')
    }
  }
  async function remove() {
    setBusy(true)
    try {
      await call('/' + chat.id + '/delete', { version: chat.version })
      setChat(newChat())
      await load()
    } catch (e) {
      setError(problem((e as Error).message))
      setBusy(false)
    } finally {
      setConfirm(false)
    }
  }
  return (
    <section className="chat">
      <div className="page-heading">
        <h1>AI Assistant</h1>
        <span className="stamp">Hermes · ContextManager</span>
      </div>
      <div className="chat-layout">
        <section className="panel threads">
          <button
            className="primary"
            disabled={busy}
            onClick={() => {
              setChat(newChat())
              setDraft('')
              setError('')
              setConfirm(false)
            }}
          >
            <Plus size={17} />새 대화
          </button>
          <h2>
            <History size={16} />
            대화 이력
            <button
              disabled={busy}
              onClick={() => load(chat.id)}
              aria-label="이력 새로고침"
            >
              <RefreshCw size={15} />
            </button>
          </h2>
          <div className="thread-list">
            {items.length === 0 && <p>저장된 대화가 없습니다.</p>}
            {items.map((item) => (
              <button
                key={item.id}
                disabled={busy}
                aria-current={chat.id === item.id ? 'true' : undefined}
                onClick={() => load(item.id)}
              >
                <MessageSquare size={15} />
                <span>
                  {item.title}
                  <small>
                    {new Date(item.updated).toLocaleString('ko-KR')}
                  </small>
                </span>
              </button>
            ))}
          </div>
        </section>
        <article className="panel conversation">
          <div className="chat-title">
            <h2>{chat.turns[0]?.question || '새 대화'}</h2>
            {chat.version > 0 && (
              <button
                disabled={locked}
                aria-label="대화 삭제"
                onClick={() => setConfirm(true)}
              >
                <Trash2 size={17} />
              </button>
            )}
          </div>
          {confirm && (
            <div className="warning">
              플랫폼의 이 대화를 삭제할까요? Hermes와 ContextManager의 기록은
              유지됩니다.<button onClick={() => setConfirm(false)}>취소</button>
              <button disabled={busy} onClick={remove}>
                삭제 확인
              </button>
            </div>
          )}
          <div className="messages" ref={bottom} aria-live="polite">
            {!chat.version && !pending && (
              <div className="chat-intro">
                <Bot size={32} />
                <h2>어떤 설비가 궁금하신가요?</h2>
                <p>
                  설비명과 알람 코드를 함께 적어 주세요. 같은 대화에서 이어서
                  질문할 수 있습니다.
                </p>
              </div>
            )}
            {chat.turns.map((turn, i) => (
              <div key={i} className="exchange">
                <div className="question">{turn.question}</div>
                <h3>
                  <Bot size={19} />
                  Hermes <small>이전 문답 {turn.context_pairs}쌍 참조</small>
                </h3>
                {turn.answer ? (
                  <div className="reply">{turn.answer}</div>
                ) : turn.status === 'sending' ? (
                  <p>응답을 기다리는 중입니다.</p>
                ) : (
                  <div className="warning">{problem(turn.status)}</div>
                )}
                {!!turn.evidence?.length && (
                  <details>
                    <summary>
                      <BookOpen size={15} />
                      검색 근거 {turn.evidence.length}건
                    </summary>
                    {turn.evidence.map((e) => (
                      <p key={e.id}>
                        [{e.id}] {e.type === 'code' ? '코드' : '문서'} ·{' '}
                        {e.label || '제목 없음'}
                      </p>
                    ))}
                  </details>
                )}
                {turn.task_id && (
                  <small className="task">작업 {turn.task_id}</small>
                )}
              </div>
            ))}
            {pending && (
              <>
                <div className="question">{pending}</div>
                <p>Hermes에서 답변을 준비하고 있습니다.</p>
              </>
            )}
          </div>
          {error && (
            <div className="warning" role="alert">
              {error}
              <button disabled={busy} onClick={() => load(chat.id)}>
                새로고침
              </button>
            </div>
          )}
          <form
            onSubmit={(e) => {
              e.preventDefault()
              send()
            }}
          >
            <textarea
              rows={2}
              aria-label="질문"
              maxLength={3000}
              placeholder={
                chat.version
                  ? '이 대화에 이어서 질문하세요'
                  : '질문을 입력하세요'
              }
              value={draft}
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={(e) => {
                if (
                  e.key === 'Enter' &&
                  !e.shiftKey &&
                  !e.nativeEvent.isComposing
                ) {
                  e.preventDefault()
                  send()
                }
              }}
            />
            <button
              className="primary"
              disabled={locked || !!error || confirm || !draft.trim()}
            >
              <Send size={16} />
              전송
            </button>
          </form>
          <small className="chat-hint">
            이 PC에 대화 저장 · 최근 문답 최대 10쌍 전달 · Shift + Enter로
            줄바꿈
          </small>
        </article>
      </div>
    </section>
  )
}
