import { useEffect, useState } from 'react'
import {
  ArrowLeft,
  ChevronRight,
  ClipboardCheck,
  History,
  Server,
} from 'lucide-react'
import { go, useRoute } from '../portal/src/navigation'
export const manage = '/control/restarts'
export const audit = '/control/audit'
export type Session = {
  managed_services?: string[]
  mode: string
  user_id: string
  csrf_token: string | null
}
type Action = 'start' | 'restart'
type Ticket = {
  request_id: string
  action: Action
  reason: string
  requested_by: string
  created_at: string
  expires_at: string
  status: string
  decided_by: string | null
  decision_reason: string | null
  result_code: string | null
  resolution: string | null
  impact: string[]
  state_revision: number
  config_version: string
}
type Board = {
  state: string
  idle: boolean
  executor_online: boolean
  allowed: Action[]
  state_revision: number
  driver: string
  checked_at: string | null
  items: Ticket[]
}
type Entry = {
  event_id: string
  request_id: string | null
  at: string
  actor: string
  action: string
  result: string
}
type Page = { items: Entry[]; next_cursor: string | null }
const text: Record<string, string> = {
  operator: '운영자',
  approver: '승인자',
  executor: '실행기',
  system: '시스템',
  denied: '접근 거부',
  start: '시작',
  restart: '재시작',
  stopped: '정지',
  ready: '정상',
  not_ready: '준비 실패',
  unknown: '확인 불가',
  pending: '승인 대기',
  approved: '승인 완료',
  rejected: '반려',
  invalidated: '무효',
  expired: '만료',
  executing: '실행 중',
  verifying: '준비 확인 중',
  succeeded: '성공',
  failed: '실패',
  indeterminate: '결과 불명',
  MANUALLY_CLOSED: '현장 대조 후 수동 종료',
  COMMAND_FAILED: '서비스 명령 실패',
  FINAL_CHECK_FAILED: '실행 직전 조건 불일치',
  HEARTBEAT_GAP: '상태 확인 중단',
  READY_TWICE: '새 인스턴스 상태 점검 2회 통과',
  TTL: '승인 시간 초과',
  PRECONDITION_CHANGED: '실행 조건 변경',
  EXECUTOR_RESTARTED: '실행기 재시작',
  VERIFY_TIMEOUT: '준비 확인 시간 초과',
  EXECUTION_UNCERTAIN: '실행 여부 확인 필요',
  STATE_CHANGED: '상태가 변경되었습니다. 최신 상태를 확인하세요.',
  IN_PROGRESS: '처리 중인 요청이 있습니다.',
  ALREADY_CLOSED: '이미 처리된 요청입니다.',
  FORBIDDEN: '접근 키와 권한을 확인하세요.',
  STORE_UNAVAILABLE: '기록 저장소를 확인하세요.',
  INVALID_REASON: '사유를 1~300자로 입력하세요.',
}
const label = (code: string) => (Object.hasOwn(text, code) ? text[code] : code)
const date = (v: string | null) => (v ? v.slice(0, 19).replace('T', ' ') : '—')
const locked = (t: Ticket) =>
  ['pending', 'approved', 'executing', 'verifying', 'indeterminate'].includes(
    t.status,
  )
const badge = (value: string) => (
  <span className={'state ' + value}>{label(value)}</span>
)

function Command({
  onSend,
  action,
}: {
  onSend: (choice: string, reason: string) => Promise<void>
  action?: Action
}) {
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [confirmed, setConfirmed] = useState(false)
  const send = async (choice: string) => {
    setBusy(true)
    try {
      await onSend(choice, reason.trim())
    } finally {
      setBusy(false)
      setConfirmed(false)
    }
  }
  const disabled = busy || !reason.trim()
  return (
    <div className="command">
      <label>
        {action ? '요청' : '결정'} 사유
        <input
          value={reason}
          onChange={(e) => setReason(e.target.value)}
          placeholder="사유를 입력하세요 (최대 300자)"
          maxLength={300}
        />
      </label>
      <div className="actions">
        {!action && (
          <button
            className="decline"
            disabled={disabled}
            onClick={() => send('reject')}
          >
            반려
          </button>
        )}
        <label>
          <input
            type="checkbox"
            checked={confirmed}
            onChange={(e) => setConfirmed(e.target.checked)}
          />
          {action ? '대상과 영향 확인' : '승인 시 즉시 실행됨을 확인'}
        </label>
        <button
          className="primary"
          disabled={disabled || !confirmed}
          onClick={() => send(action ?? 'approve')}
        >
          <ClipboardCheck size={16} />
          {action ? label(action) + ' 요청' : '승인'}
        </button>
      </div>
    </div>
  )
}

export function Recovery({
  token,
  session,
  title,
  expire,
}: {
  token: string
  session: Session
  title: string
  expire: () => void
}) {
  const { path, params } = useRoute()
  const managed = session.managed_services?.length === 2
  const target = managed
    ? params.get('target') === 'hermes'
      ? 'hermes'
      : 'rag'
    : 'test-worker'
  const name =
    target === 'rag'
      ? 'EquipmentRAG'
      : target === 'hermes'
        ? 'Hermes'
        : '로컬 시험 워커'
  function navigate(url: string) {
    go(
      managed
        ? url + (url.includes('?') ? '&' : '?') + 'target=' + target
        : url,
    )
  }
  const auditing = path === audit
  const filter = params.get('request_id') || ''
  const id = path.startsWith(manage + '/') ? path.slice(manage.length + 1) : ''
  const operator = session.user_id === 'operator'
  const [board, setBoard] = useState<Board>()
  const [ticket, setTicket] = useState<Ticket>()
  const [events, setEvents] = useState<Page>()
  const [failure, setFailure] = useState('')
  const [message, setMessage] = useState('')
  const [version, refresh] = useState(0)
  const [controller] = useState(() => new AbortController())
  useEffect(() => () => controller.abort(), [controller])
  async function api<T>(
    resource: string,
    signal: AbortSignal,
    body?: object,
  ): Promise<T> {
    const res = await fetch(
      '/ai/api/v1/' +
        (managed ? 'managed/' + target + '/' : '') +
        resource +
        (resource.includes('?') ? '&' : '?') +
        'project_id=local',
      {
        signal: AbortSignal.any([signal, AbortSignal.timeout(6000)]),
        cache: 'no-store',
        redirect: 'error',
        headers: {
          Authorization: 'Bearer ' + token,
          ...(body
            ? {
                'Content-Type': 'application/json',
                'X-CSRF-Token': session.csrf_token ?? '',
                'Idempotency-Key': crypto.randomUUID(),
              }
            : {}),
        },
        method: body ? 'POST' : 'GET',
        body: body ? JSON.stringify(body) : undefined,
      },
    )
    if (res.status === 401 && !signal.aborted) expire()
    const result = await res.json()
    if (!res.ok) throw new Error(result.code)
    return result
  }
  useEffect(() => {
    const ctrl = new AbortController()
    const signal = ctrl.signal
    let timer: number
    async function load() {
      try {
        if (auditing) {
          const query = new URLSearchParams({ limit: '25' })
          if (filter) query.set('request_id', filter)
          query.set('service_id', target)
          for (const name of ['from', 'to']) {
            const value = params.get(name)
            if (value) query.set(name, new Date(value + 'Z').toISOString())
          }
          const cursor = params.get('cursor')
          if (cursor) query.set('cursor', cursor)
          const page = await api<Page>('audit?' + query, signal)
          if (!signal.aborted) setEvents(page)
        } else {
          const data = await api<Board>('restarts', signal)
          const detail = id
            ? (data.items.find((t) => t.request_id === id) ??
              (await api<Ticket>('restarts/' + encodeURIComponent(id), signal)))
            : undefined
          if (!signal.aborted) {
            setBoard(data)
            setTicket(detail)
          }
        }
        if (!signal.aborted) setFailure('')
      } catch {
        if (!signal.aborted)
          setFailure(
            '최신 정보를 읽지 못했습니다. 연결과 요청 번호를 확인하세요.',
          )
      } finally {
        if (!signal.aborted && !auditing) timer = window.setTimeout(load, 2000)
      }
    }
    load()
    return () => {
      ctrl.abort()
      clearTimeout(timer)
    }
  }, [version])
  async function send(choice: string, reason: string) {
    setMessage('')
    const signal = controller.signal
    try {
      const t = await api<Ticket>(
        id ? 'restarts/' + id + '/decision' : 'restarts',
        signal,
        id
          ? { decision: choice, reason }
          : {
              action: choice,
              reason,
              state_revision: board?.state_revision,
              service_id: target,
            },
      )
      if (signal.aborted) return
      if (!id) navigate(manage + '/' + t.request_id)
      else setTicket(t)
    } catch (err) {
      if (!signal.aborted)
        setMessage(
          err instanceof Error && Object.hasOwn(text, err.message)
            ? label(err.message)
            : '처리 결과를 확인할 수 없습니다. 재요청 전에 목록과 감사 이력을 확인하세요.',
        )
    } finally {
      if (!signal.aborted) refresh((v) => v + 1)
    }
  }
  const active = board?.items.find(locked)
  const action = board?.allowed[0]
  function nextPage(cursor: string) {
    const query = new URLSearchParams(params)
    query.delete('target')
    query.set('cursor', cursor)
    navigate(audit + '?' + query)
  }
  return (
    <section className="recovery">
      <div className="page-heading">
        <h1>{title}</h1>
        <div className="stamp">
          UTC{' '}
          {auditing ? (
            <button className="link" onClick={() => refresh((v) => v + 1)}>
              새로고침
            </button>
          ) : (
            date(board?.checked_at ?? null) + ' · 2초마다 조회'
          )}
        </div>
      </div>
      {managed && !id && (
        <div className="bar panel">
          <h2>대상 서비스</h2>
          <div className="actions">
            {['rag', 'hermes'].map((t) => (
              <button
                key={t}
                aria-pressed={target === t}
                className={target === t ? 'primary' : 'link'}
                onClick={() => go(path + '?target=' + t)}
              >
                {t === 'rag' ? 'EquipmentRAG' : 'Hermes'}
              </button>
            ))}
          </div>
        </div>
      )}
      {(id || auditing) && (
        <button className="link back" onClick={() => navigate(manage)}>
          <ArrowLeft size={16} />
          요청 목록
        </button>
      )}
      {auditing && (
        <form
          className="panel filters"
          onSubmit={(e) => {
            e.preventDefault()
            const values = new URLSearchParams()
            new FormData(e.currentTarget).forEach((v, k) => {
              if (String(v).trim()) values.set(k, String(v).trim())
            })
            navigate(audit + (values.size ? '?' + values : ''))
          }}
        >
          <label>
            서비스
            <input value={name} readOnly />
          </label>
          <label>
            요청 번호
            <input
              name="request_id"
              defaultValue={filter}
              maxLength={32}
              placeholder="전체 요청"
            />
          </label>
          <label>
            시작 (UTC)
            <input
              type="datetime-local"
              name="from"
              defaultValue={params.get('from') || ''}
            />
          </label>
          <label>
            종료 전 (UTC)
            <input
              type="datetime-local"
              name="to"
              defaultValue={params.get('to') || ''}
            />
          </label>
          <button className="primary">조회</button>
          <button
            type="button"
            className="link"
            onClick={() => navigate(audit)}
          >
            초기화
          </button>
        </form>
      )}
      {(failure || message) && (
        <div className="warning" role="alert">
          {failure || message}
        </div>
      )}
      {failure ? null : auditing ? (
        <article className="panel">
          <div className="bar">
            <h2>
              <History size={18} />{' '}
              {filter ? '요청별 감사 이력' : '전체 감사 이력'}
            </h2>
            {(filter || params.has('cursor')) && (
              <button className="link" onClick={() => navigate(audit)}>
                전체 보기
              </button>
            )}
          </div>
          {events?.items.map((e) => (
            <div className="record" key={e.event_id}>
              <time>{date(e.at)}</time>
              <b>{label(e.actor)}</b>
              {badge(e.action)}
              <span>{label(e.result)}</span>
              {e.request_id && (
                <button
                  className="link"
                  onClick={() => navigate(manage + '/' + e.request_id)}
                >
                  {e.request_id.slice(0, 8)} <ChevronRight size={15} />
                </button>
              )}
            </div>
          ))}
          {events?.items.length === 0 && <p>기록이 없습니다.</p>}
          {events?.next_cursor && (
            <button
              className="link more"
              onClick={() => nextPage(events.next_cursor!)}
            >
              이전 기록 보기
            </button>
          )}
        </article>
      ) : !board ? (
        <p>상태를 확인하고 있습니다.</p>
      ) : (
        <>
          <article className="panel">
            <div className="bar">
              <h2>
                <Server size={18} />
                {name}{' '}
                {target === 'rag' && board.state === 'ready' ? (
                  <span className="state ready">API 응답</span>
                ) : (
                  badge(board.state)
                )}
              </h2>
              <span>
                {managed
                  ? '로컬 관리'
                  : board.driver === 'lab'
                    ? 'Lab'
                    : 'Windows SCM'}{' '}
                · 실행기 {board.executor_online ? '연결됨' : '미연결'} ·{' '}
                {board.state === 'unknown'
                  ? '작업 여부 미확인'
                  : board.idle
                    ? '작업 없음'
                    : '작업 중'}
              </span>
            </div>
            <p>
              {managed
                ? target === 'rag'
                  ? '재시작 중 지식 검색과 Hermes의 검색 연동이 일시 중단됩니다. API 응답은 검색 품질을 보장하지 않습니다.'
                  : '재시작 중 AI Assistant 연결이 일시 중단됩니다. 대기·실행 중인 작업이 있으면 재시작할 수 없습니다.'
                : '시험 워커만 제어합니다. EquipmentRAG와 Hermes는 조회 전용입니다.'}
            </p>
            {active?.status === 'indeterminate' && (
              <div className="warning">
                결과 불명으로 잠겼습니다. 현장에서 서비스 상태와 감사 기록을
                대조하세요.
              </div>
            )}
            {!id &&
              operator &&
              (active ? (
                <button
                  className="link more"
                  onClick={() => navigate(manage + '/' + active.request_id)}
                >
                  진행 중인 요청 확인 <ChevronRight size={16} />
                </button>
              ) : action ? (
                <Command
                  key={board.state_revision}
                  action={action}
                  onSend={send}
                />
              ) : (
                <p>
                  {managed
                    ? '플랫폼이 시작한 서비스만 유휴 상태에서 재시작할 수 있습니다. 실행기와 포트 점유 여부를 확인하세요.'
                    : '정지 상태에서 시작하거나, 작업이 없고 준비에 실패했을 때 재시작할 수 있습니다.'}
                </p>
              ))}
          </article>
          {ticket ? (
            <article className="panel">
              <div className="bar">
                <h2>
                  <ClipboardCheck size={19} />
                  {label(ticket.action)} 요청 {badge(ticket.status)}
                </h2>
                {!operator && (
                  <button
                    className="link"
                    onClick={() =>
                      navigate(audit + '?request_id=' + ticket.request_id)
                    }
                  >
                    <History size={16} />
                    감사 이력
                  </button>
                )}
              </div>
              <dl>
                <dt>요청 번호</dt>
                <dd>{ticket.request_id}</dd>
                <dt>요청자</dt>
                <dd>
                  {label(ticket.requested_by)} · {date(ticket.created_at)}
                </dd>
                <dt>영향 범위</dt>
                <dd>
                  {ticket.impact.join(', ')} ·{' '}
                  {managed
                    ? '설정 ' + ticket.config_version.split(':')[1]
                    : ticket.config_version}{' '}
                  · 상태 번호 {ticket.state_revision}
                </dd>
                <dt>요청 사유</dt>
                <dd>{ticket.reason}</dd>
                <dt>승인 만료</dt>
                <dd>{date(ticket.expires_at)}</dd>
                {ticket.decided_by && (
                  <>
                    <dt>결정 사유</dt>
                    <dd>
                      {label(ticket.decided_by)} · {ticket.decision_reason}
                    </dd>
                  </>
                )}
                {ticket.resolution && (
                  <>
                    <dt>현장 확인</dt>
                    <dd>{ticket.resolution}</dd>
                  </>
                )}
                {ticket.result_code && (
                  <>
                    <dt>처리 결과</dt>
                    <dd>{label(ticket.result_code)}</dd>
                  </>
                )}
              </dl>
              {ticket.status === 'pending' &&
                (operator ? (
                  <p>별도 승인자의 결정을 기다리고 있습니다.</p>
                ) : (
                  <Command onSend={send} />
                ))}
            </article>
          ) : (
            <article className="panel">
              <div className="bar">
                <h2>
                  <ClipboardCheck size={19} />
                  최근 요청
                </h2>
                <span>최근 50건 · {board.items.length}건 표시</span>
              </div>
              {board.items.length === 0 && <p>등록된 요청이 없습니다.</p>}
              {board.items.map((t) => (
                <button
                  key={t.request_id}
                  className="record"
                  onClick={() => navigate(manage + '/' + t.request_id)}
                >
                  <time>{date(t.created_at)}</time>
                  <b>{label(t.action)}</b>
                  {badge(t.status)}
                  <span>{t.reason}</span>
                  <ChevronRight size={16} />
                </button>
              ))}
            </article>
          )}
        </>
      )}
    </section>
  )
}
