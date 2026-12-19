import { useEffect, useState } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Activity,
  BookOpen,
  ClipboardCheck,
  History,
  Box,
  ChevronRight,
  Clock3,
  KeyRound,
  LayoutDashboard,
  LogOut,
  Menu,
  RefreshCw,
  Server,
  ShieldCheck,
  Sparkles,
  X,
} from 'lucide-react'
import {
  Center,
  Detail,
  ServiceTable,
  Summary,
} from '../../control-center/Center'
import { time, statusText, type Service } from '../../control-center/model'
import { center, go, useRoute } from './navigation'
import './style.css'
import './live.css'
import { LogAssistant } from './LogAssistant'
import { Analysis } from './Analysis'
import { Assistant } from './Assistant'
import { Documents } from './Documents'
import {
  Recovery,
  type Session,
  manage,
  audit,
} from '../../control-center/Recovery'

type DetailResult = {
  service: Service
  observed_at: string
  affected_work: string[]
  events: { at: string; code: string; message: string }[]
}
type LiveSnapshot = { mode: 'live'; observed_at: string; items: Service[] }
const messages: Record<string, string> = {
  WORKER_ALIVE: '작업 스레드가 정상적으로 응답합니다.',
  WORKER_STOPPED: '서버는 응답하지만 작업 스레드가 중단되었습니다.',
  LIVENESS_ONLY: '서버 응답을 확인했습니다. 검색 준비 여부는 미확인입니다.',
  TIMEOUT: '상태 점검 제한 시간을 초과했습니다.',
  CONNECTION_ERROR: '서비스에 연결하지 못했습니다.',
  WAITING: '첫 상태 점검을 기다리고 있습니다.',
  STALE: '최근 점검 결과가 오래되었습니다.',
  ACCESS_DENIED: '상태 API에 접근할 수 없습니다.',
  HTTP_ERROR: '상태 API가 오류를 반환했습니다.',
}
function describe(service: Service) {
  return messages[service.reason] ?? '상태 응답 형식이나 버전을 확인하세요.'
}
async function get<T>(
  path: string,
  key: string,
  signal: AbortSignal,
): Promise<T> {
  const res = await fetch(
    '/ai/api/v1/' + path + (path === 'session' ? '' : '?project_id=local'),
    {
      signal: AbortSignal.any([signal, AbortSignal.timeout(5000)]),
      cache: 'no-store',
      redirect: 'error',
      headers: { Authorization: 'Bearer ' + key },
    },
  )
  if (!res.ok) throw new Error(String(res.status))
  return res.json()
}
function SignIn({
  login,
  expired,
}: {
  login: (key: string, session: Session) => void
  expired: boolean
}) {
  const [message, setMessage] = useState(
    expired ? '접근 키가 변경됐거나 접근이 만료되었습니다.' : '',
  )
  const [busy, setBusy] = useState(false)
  return (
    <div className="auth">
      <form
        className="panel"
        onSubmit={async (e) => {
          e.preventDefault()
          const key = String(new FormData(e.currentTarget).get('key')).trim()
          setBusy(true)
          try {
            const result = await get<Session>(
              'session',
              key,
              new AbortController().signal,
            )
            if (result.mode !== 'live') throw new Error('mode')
            login(key, result)
          } catch (err) {
            setMessage(
              err instanceof Error && err.message === '401'
                ? '접근 키를 다시 확인하세요.'
                : '플랫폼 API에 연결할 수 없습니다.',
            )
          } finally {
            setBusy(false)
          }
        }}
      >
        <div className="brand">
          <span>
            <Box size={26} />
          </span>
          <div>
            Equipment AI<small>PLATFORM</small>
          </div>
        </div>
        <h1>Equipment AI 로그인</h1>
        <p>
          조회용 <code>viewer.key</code> 또는 발급받은 역할별 키를 입력하세요.
          키는 현재 화면에서만 사용합니다.
        </p>
        <label>
          접근 키
          <input
            name="key"
            type="password"
            required
            autoComplete="off"
            maxLength={128}
          />
        </label>
        {message && <p role="alert">{message}</p>}
        <button disabled={busy} className="primary">
          <KeyRound size={17} />
          {busy ? '확인 중' : '로그인'}
        </button>
      </form>
    </div>
  )
}
function Live() {
  const { path } = useRoute()
  const [key, setKey] = useState('')
  const [session, setSession] = useState<Session>()
  const operator = session?.user_id === 'operator'
  const approver = session?.user_id === 'approver'
  const analyst = session?.user_id === 'analyst'
  const analysis = analyst && path === '/analysis'
  const chatUser = session?.user_id === 'assistant'
  const chat = (analyst || chatUser) && path === '/assistant'
  const reader = session?.user_id === 'reader'
  const documents = reader && path === '/documents'
  const management =
    ((operator || approver) &&
      (path === manage || path.startsWith(manage + '/'))) ||
    (approver && path === audit)
  const [expired, setExpired] = useState(false)
  const [list, setList] = useState<LiveSnapshot>()
  const [detail, setDetail] = useState<DetailResult>()
  const [failure, setFailure] = useState('')
  const [busy, setBusy] = useState(false)
  const [cycle, setCycle] = useState(0)
  const [drawer, setDrawer] = useState(false)
  const id = path.startsWith(center + '/') ? path.slice(center.length + 1) : ''
  const home = path === '/',
    assistant = path === '/assistant'
  const title = analysis
    ? '로그·알람 분석'
    : documents
      ? '문서 검색 및 답변'
      : management
        ? path === audit
          ? '감사 이력'
          : path === manage
            ? '서비스 실행 관리'
            : '요청 상세'
        : home
          ? '통합 포털'
          : assistant
            ? 'AI Assistant'
            : id
              ? '서비스 상세'
              : '서비스 현황'
  function logout(expired = false) {
    setKey('')
    setSession(undefined)
    setExpired(expired)
    setList(undefined)
    setDetail(undefined)
    setFailure('')
    setDrawer(false)
  }
  useEffect(() => {
    if (!key || management || documents || chat || analysis) return
    const ctrl = new AbortController()
    let pending = false
    async function refresh() {
      if (pending || document.hidden) return
      pending = true
      setBusy(true)
      try {
        if (id) {
          if (!['rag', 'hermes'].includes(id)) throw new Error('404')
          const response = await get<DetailResult>(
            'services/' + id,
            key,
            ctrl.signal,
          )
          if (ctrl.signal.aborted) return
          if (
            response.service.id !== id ||
            !Array.isArray(response.events) ||
            !Object.hasOwn(statusText, response.service.status)
          )
            throw new Error('contract')
          setDetail(response)
        } else {
          const response = await get<LiveSnapshot>('services', key, ctrl.signal)
          if (ctrl.signal.aborted) return
          if (
            response.mode !== 'live' ||
            !Array.isArray(response.items) ||
            response.items.length !== 2 ||
            !['rag', 'hermes'].every((id) =>
              response.items.some(
                (s) => s.id === id && Object.hasOwn(statusText, s.status),
              ),
            )
          )
            throw new Error('contract')
          setList(response)
        }
        setFailure('')
      } catch (err) {
        if (ctrl.signal.aborted) return
        if (err instanceof Error && ['401', '403'].includes(err.message))
          logout(true)
        else if (err instanceof Error && err.message === '404') {
          setDetail(undefined)
          setFailure('조회할 서비스를 찾을 수 없습니다.')
        } else {
          setList(undefined)
          setDetail(undefined)
          setFailure(
            '플랫폼 조회 실패 · 백엔드 연결을 확인하고 다시 읽기를 누르세요.',
          )
        }
      } finally {
        pending = false
        if (!ctrl.signal.aborted) setBusy(false)
      }
    }
    refresh()
    const timer = setInterval(refresh, 30000)
    document.addEventListener('visibilitychange', refresh)
    return () => {
      ctrl.abort()
      clearInterval(timer)
      document.removeEventListener('visibilitychange', refresh)
    }
  }, [key, id, cycle, management, documents, chat, analysis])
  const current = detail?.service.id === id ? detail : undefined
  const observed = id ? current?.observed_at : list?.observed_at
  useEffect(() => {
    if (!key || !observed) return
    const frame = requestAnimationFrame(() => {
      const { focus, scroll } = history.state || {}
      if (focus) document.getElementById(focus)?.focus({ preventScroll: true })
      window.scrollTo(0, scroll || 0)
    })
    return () => cancelAnimationFrame(frame)
  }, [path, !!observed, key])
  useEffect(() => {
    const escape = (event: KeyboardEvent) => {
      if (event.key === 'Escape') setDrawer(false)
    }
    window.addEventListener('keydown', escape)
    return () => window.removeEventListener('keydown', escape)
  }, [])
  if (!key || !session)
    return (
      <SignIn
        expired={expired}
        login={(k, s) => {
          setSession(s)
          if (s.user_id === 'analyst' && path === '/') go('/analysis', true)
          if (s.user_id === 'assistant' && path === '/') go('/assistant', true)
          if (s.user_id === 'reader' && path === '/') go('/documents', true)
          setKey(k)
        }}
      />
    )
  const nav = (to: string, label: string, Icon: typeof Server) => (
    <button
      aria-current={
        to === path ||
        (to === center && id) ||
        (to === manage && path.startsWith(manage + '/'))
          ? 'page'
          : undefined
      }
      onClick={() => {
        setDrawer(false)
        go(to)
      }}
    >
      <Icon size={18} />
      {label}
    </button>
  )
  const services = list?.items ?? []
  return (
    <>
      <header>
        <button
          className="mobile"
          aria-label="메뉴 열기"
          onClick={() => setDrawer(true)}
        >
          <Menu />
        </button>
        <div className="crumb">
          <Activity size={17} />
          {analysis || chat
            ? '워크스페이스'
            : documents
              ? '지식 검색'
              : 'Control Center'}{' '}
          <ChevronRight size={14} />
          <strong>{title}</strong>
        </div>
        <span className="live-label">
          <i />
          {analysis
            ? '읽기 전용'
            : chat
              ? '대화 모드'
              : documents
                ? '문서 열람'
                : management
                  ? session.managed_services?.length
                    ? '로컬 서비스 관리'
                    : '시험 서비스 전용'
                  : '실서비스 조회'}
        </span>
        <button className="user" onClick={() => logout()}>
          <LogOut size={16} />
          로그아웃
        </button>
      </header>
      {drawer && (
        <button
          className="shade"
          onClick={() => setDrawer(false)}
          aria-label="메뉴 닫기"
        />
      )}
      <aside className={drawer ? 'open' : ''}>
        <div className="brand">
          <span>
            <Box size={26} />
          </span>
          <div>
            Equipment AI<small>PLATFORM</small>
          </div>
          <button
            className="mobile"
            onClick={() => setDrawer(false)}
            aria-label="닫기"
          >
            <X />
          </button>
        </div>
        <div className="project">
          <Server size={18} />
          로컬 AI 서버
        </div>
        <nav>
          <h4>워크스페이스</h4>
          {nav('/', '통합 포털', LayoutDashboard)}
          {analyst && nav('/analysis', '로그·알람 분석', Activity)}
          {reader && nav('/documents', '문서 검색 및 답변', BookOpen)}
          {nav('/assistant', 'AI Assistant', Sparkles)}
          <h4>Control Center</h4>
          {nav(center, '서비스 현황', Server)}
          {(operator || approver) &&
            nav(manage, '서비스 실행 관리', ClipboardCheck)}
          {approver && nav(audit, '감사 이력', History)}
        </nav>
        <div className="bottom">
          <div>
            <ShieldCheck size={16} />
            {analyst
              ? '설비 분석자'
              : chatUser
                ? '대화 사용자'
                : reader
                  ? '문서 열람자'
                  : operator
                    ? '운영자'
                    : approver
                      ? '승인자'
                      : '읽기 전용'}{' '}
            <span>
              {analyst
                ? 'Phase 3'
                : chatUser || reader
                  ? 'Phase 2'
                  : operator || approver
                    ? 'Phase 1B'
                    : 'Phase 1A'}
            </span>
          </div>
        </div>
      </aside>
      <main>
        <div className="inner">
          {analyst && chat ? (
            <LogAssistant
              token={key}
              csrf={session.csrf_token}
              expire={() => logout(true)}
            />
          ) : analysis ? (
            <Analysis
              token={key}
              csrf={session.csrf_token}
              expire={() => logout(true)}
            />
          ) : chat ? (
            <Assistant
              token={key}
              csrf={session.csrf_token}
              expire={() => logout(true)}
            />
          ) : documents ? (
            <Documents
              token={key}
              csrf={session.csrf_token}
              expire={() => logout(true)}
            />
          ) : management ? (
            <Recovery
              key={path + location.search}
              token={key}
              session={session}
              title={title}
              expire={() => logout(true)}
            />
          ) : (
            <>
              <div className="page-heading">
                <h1>{title}</h1>
                <div className="stamp">
                  <Clock3 size={15} />
                  조회{' '}
                  {observed
                    ? observed.slice(0, 10) + ' ' + time(observed) + ' UTC'
                    : '—'}
                  <button
                    disabled={busy}
                    aria-label="다시 읽기"
                    className="refresh"
                    onClick={() => setCycle((c) => c + 1)}
                  >
                    <RefreshCw size={16} className={busy ? 'spin' : ''} />
                  </button>
                </div>
              </div>
              {failure && (
                <div className="warning" role="alert">
                  {failure}
                </div>
              )}
              {!observed ? (
                !failure && (
                  <div className="panel empty">불러오는 중입니다.</div>
                )
              ) : current ? (
                <Detail
                  key={id}
                  role="viewer"
                  s={current.service}
                  description={describe(current.service)}
                  history={current.events}
                  logEntries={null}
                  job={current.affected_work.join(', ')}
                  advice={
                    '점검 주기 ' +
                    current.service.interval_seconds +
                    '초 · ' +
                    current.service.reason
                  }
                />
              ) : path === center ? (
                <Center items={services} />
              ) : home || assistant ? (
                <div className="overview live-grid">
                  <div>
                    <article className="panel jobs">
                      <h2>{home ? '업무별 연결 상태' : 'Hermes 이용 조건'}</h2>
                      {services.map((s) => (
                        <div key={s.id}>
                          <button
                            className="link"
                            onClick={() =>
                              go(
                                chatUser && s.id === 'hermes'
                                  ? '/assistant'
                                  : reader && s.id === 'rag'
                                    ? '/documents'
                                    : center + '/' + s.id,
                              )
                            }
                          >
                            {s.id === 'rag' ? '지식 검색' : 'AI Assistant'}
                            <ChevronRight size={16} />
                          </button>
                          <section>
                            <b>
                              {s.name} · {statusText[s.status]}
                            </b>
                            <p>{describe(s)}</p>
                          </section>
                        </div>
                      ))}
                      {assistant && (
                        <p className="footnote">
                          포털 대화는 assistant 키로 로그인하세요. Hermes는 같은
                          PC에서 승인된 주소로 직접 이용하세요. 모델 추론·실제
                          검색은 이 화면에서 시험하지 않습니다.
                        </p>
                      )}
                    </article>
                    {home && (
                      <article className="panel">
                        <div className="panel-head">
                          <h2>서비스 현황</h2>
                          <button className="link" onClick={() => go(center)}>
                            전체 보기 <ChevronRight size={16} />
                          </button>
                        </div>
                        <ServiceTable items={services} compact />
                      </article>
                    )}
                  </div>
                  {services.length > 0 && <Summary items={services} />}
                </div>
              ) : (
                <div className="panel empty">페이지를 찾을 수 없습니다.</div>
              )}
            </>
          )}{' '}
        </div>
      </main>
    </>
  )
}
createRoot(document.getElementById('root')!).render(<Live />)
