import { useEffect, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import {
  ArrowRight,
  Box,
  ChevronDown,
  ChevronRight,
  ChevronsUpDown,
  Clock3,
  FlaskConical,
  House,
  LayoutDashboard,
  Menu,
  RefreshCw,
  Server,
  Settings2,
  ShieldCheck,
  Sparkles,
  X,
  BookOpen,
  CircleAlert,
  Factory,
  Check,
} from 'lucide-react'
import { Center, Detail, Overview } from '../../control-center/Center'
import {
  permits,
  time,
  type Role,
  type Snapshot,
} from '../../control-center/model'
import {
  roles,
  projects,
  situations,
  info,
  historyFor,
  logsFor,
  snapshot,
  type Project,
  type Scenario,
} from './mock'
import { go, useRoute, center } from './navigation'
import Chip from './Chip'
import './style.css'

const assistant = '/assistant'
function Home({ data, operator }: { data: Snapshot; operator: boolean }) {
  const blocked = data.items.some(
    (s) => s.id === 'hermes' && s.status === 'not_ready',
  )
  const rag = data.items.find((s) => s.id === 'rag')
  return (
    <>
      <section className="hero">
        <Chip />
        <div className="hero-text">
          <div className="eyebrow">
            <Sparkles size={17} /> AI Assistant
          </div>
          <h2>설비 지식 어시스턴트</h2>
          <p>설비 코드와 기술 문서를 바탕으로 질문하고 근거를 확인하세요.</p>
          <button className="primary" onClick={() => go(assistant)}>
            이용 조건 확인 <ArrowRight size={17} />
          </button>
        </div>
      </section>
      {operator ? (
        <Overview items={data.items} />
      ) : (
        <article className="panel jobs">
          <h2>업무별 이용 상태</h2>
          <div>
            <Sparkles />
            <section>
              <b>AI Assistant</b>
              <p>
                {blocked
                  ? '작업 스레드가 중단되어 새 질문 처리가 제한됩니다.'
                  : '이 프로젝트에는 어시스턴트가 연결되지 않았습니다.'}
              </p>
            </section>
            <button className="link" onClick={() => go(assistant)}>
              이용 조건 확인 <ChevronRight size={16} />
            </button>
          </div>
          {rag && (
            <div>
              <BookOpen />
              <section>
                <b>지식 검색</b>
                <p>서버 응답을 확인했습니다. 검색 준비 여부는 미확인입니다.</p>
              </section>
            </div>
          )}
        </article>
      )}
    </>
  )
}
function Assistant({
  project,
  operator,
}: {
  project: Project
  operator: boolean
}) {
  return (
    <article className="panel detail">
      <div className="title-line">
        <span className="symbol">
          <Sparkles />
        </span>
        <h2>Hermes 이용 안내</h2>
        <span className="badge check">이용 제한</span>
      </div>
      <h3>
        {project === 'trim'
          ? '작업 스레드 중단으로 질문 처리가 제한됩니다.'
          : '이 프로젝트에 연결된 Hermes가 없습니다.'}
      </h3>
      <p>
        모의 환경에서는 실제 질문을 전송할 수 없습니다. 아래 조건을 확인한 후
        등록된 PC에서 이용하세요.
      </p>
      <ol>
        <li>Hermes를 실행하는 PC의 로컬 브라우저를 사용하세요.</li>
        <li>
          담당자에게 작업 스레드와 검색·추론 서비스의 준비 상태를 확인하세요.
        </li>
        <li>
          같은 PC에서 검증한 업무 주소를 직접 여세요. 원격 접속은 지원하지
          않습니다.
        </li>
      </ol>
      {operator && project === 'trim' && (
        <button className="primary" onClick={() => go(center + '/hermes')}>
          Hermes 상태 보기 <ArrowRight size={16} />
        </button>
      )}
    </article>
  )
}
// Remember simulation choices within this tab, never credentials.
function choice<T extends string>(
  name: string,
  values: Record<T, string>,
  fallback: T,
): T {
  try {
    const saved = sessionStorage.getItem('equipment.mock.' + name)
    if (saved && Object.hasOwn(values, saved)) return saved as T
  } catch {
    /* Storage may be unavailable for a local HTML file. */
  }
  return fallback
}
function App() {
  const { path } = useRoute()
  const [role, setRole] = useState<Role>(() =>
    choice('role', roles, 'operator'),
  )
  const [project, setProject] = useState<Project>(() =>
    choice('project', projects, 'trim'),
  )
  const [scenario, setScenario] = useState<Scenario>(() =>
    choice('scenario', situations, 'normal'),
  )
  const [drawer, setDrawer] = useState(false)
  const [data, setData] = useState<Snapshot | null>(null)
  const [busy, setBusy] = useState(false)
  const [cycle, setCycle] = useState(0)
  const [notice, setNotice] = useState('')
  const [elapsed, setElapsed] = useState(0)
  const settings = useRef<HTMLDialogElement>(null)
  const operator = permits(role, 'services')
  const control = path === center || path.startsWith(center + '/')
  const service = data?.items.find((s) => path === center + '/' + s.id)
  const title =
    path === '/'
      ? '통합 포털'
      : path === assistant
        ? 'AI Assistant'
        : path === center
          ? '서비스 현황'
          : '서비스 상세'
  const move = (to: string) => {
    setDrawer(false)
    go(to)
  }
  function configure(p: Project, r: Role, sc: Scenario) {
    settings.current?.close()
    try {
      for (const [key, value] of Object.entries({
        project: p,
        role: r,
        scenario: sc,
      }))
        sessionStorage.setItem('equipment.mock.' + key, value)
    } catch {
      /* Keep in-memory choices. */
    }
    setDrawer(false)
    if (p !== project || role !== r || sc === 'expired') {
      setData(null)
      go('/', true)
    }
    setNotice('')
    setProject(p)
    setRole(r)
    setScenario(sc)
    setElapsed(0)
    setCycle((n) => n + 1)
  }
  useEffect(() => {
    if (scenario !== 'normal') {
      setBusy(false)
      return
    }
    setBusy(true)
    const id = setTimeout(() => {
      setData(snapshot(project))
      setBusy(false)
      if (cycle) setNotice('고정된 모의 데이터를 다시 읽었습니다.')
    }, 260)
    return () => clearTimeout(id)
  }, [scenario, cycle, project, role])
  useEffect(() => {
    if (scenario !== 'offline') return
    const id = setInterval(() => setElapsed((v) => v + 1), 1000)
    return () => clearInterval(id)
  }, [scenario])
  useEffect(() => {
    if (scenario !== 'normal') return
    const poll = () => {
      if (!document.hidden) setData(snapshot(project))
    }
    const id = setInterval(poll, 30000)
    document.addEventListener('visibilitychange', poll)
    return () => {
      clearInterval(id)
      document.removeEventListener('visibilitychange', poll)
    }
  }, [scenario, project, role])
  useEffect(() => {
    if (!notice) return
    const id = setTimeout(() => setNotice(''), 2200)
    return () => clearTimeout(id)
  }, [notice])
  useEffect(() => {
    document.title = title + ' · Equipment AI Platform'
    if (!data) return
    const frame = requestAnimationFrame(() => {
      const { scroll, focus } = history.state || {}
      const el = focus && document.getElementById(focus)
      if (el) el.focus({ preventScroll: true })
      else
        document
          .querySelector<HTMLElement>('main')
          ?.focus({ preventScroll: true })
      window.scrollTo(0, scroll || 0)
    })
    return () => cancelAnimationFrame(frame)
  }, [path, !!data])
  useEffect(() => {
    function close(e: KeyboardEvent) {
      if (e.key === 'Escape') setDrawer(false)
    }
    window.addEventListener('keydown', close)
    return () => window.removeEventListener('keydown', close)
  }, [])
  const nav = (to: string, label: string, Icon: typeof House) => (
    <button
      aria-current={
        (to === center ? control : to === path) ? 'page' : undefined
      }
      onClick={() => move(to)}
    >
      <Icon size={18} />
      {label}
    </button>
  )
  const options = (Object.keys(projects) as Project[]).map((k) => (
    <option key={k} value={k}>
      {projects[k]}
    </option>
  ))
  const openSettings = () => {
    setDrawer(false)
    settings.current?.querySelector('form')?.reset()
    settings.current?.showModal()
  }
  const expired = scenario === 'expired'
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
          <House size={16} />
          <ChevronRight size={14} />
          {control ? 'Control Center' : '워크스페이스'}
          <ChevronRight size={14} />
          <strong>{title}</strong>
        </div>
        <button className="mock" onClick={openSettings}>
          <FlaskConical size={15} />
          모의 환경
        </button>
        <button className="user" onClick={openSettings}>
          <span className="avatar">MK</span>
          {expired ? '세션 만료' : roles[role]}
          <ChevronDown size={15} />
        </button>
      </header>
      {drawer && (
        <button
          className="shade"
          aria-label="메뉴 닫기"
          onClick={() => setDrawer(false)}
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
        {!expired && (
          <>
            <label className="project">
              <Factory size={18} />
              <b>{projects[project]}</b>
              <ChevronsUpDown size={16} />
              <select
                aria-label="프로젝트 선택"
                value={project}
                onChange={(e) =>
                  configure(e.target.value as Project, role, scenario)
                }
              >
                {options}
              </select>
            </label>
            <nav>
              <h4>워크스페이스</h4>
              {nav('/', '통합 포털', LayoutDashboard)}
              {nav(assistant, 'AI Assistant', Sparkles)}
              {operator && (
                <>
                  <h4>Control Center</h4>
                  {nav(center, '서비스 현황', Server)}
                </>
              )}
            </nav>
          </>
        )}
        <div className="bottom">
          <button onClick={openSettings}>
            <Settings2 size={18} />
            모의 설정
          </button>
          <div>
            <ShieldCheck size={15} />
            읽기 전용 <span>v0.1.0</span>
          </div>
        </div>
      </aside>
      <main tabIndex={-1}>
        <div className="inner">
          <div className="page-heading">
            <h1>{expired ? '세션 만료' : title}</h1>
            {!expired && (
              <div className="stamp">
                <Clock3 size={15} />
                마지막 확인 {data ? time(data.observed_at) + ' UTC' : '—'}
                <button
                  className="refresh"
                  disabled={busy}
                  aria-label="다시 읽기"
                  title="다시 읽기"
                  onClick={() =>
                    scenario === 'offline'
                      ? setNotice(
                          '모의 연결이 끊겨 있습니다. 기본 상태로 복원하세요.',
                        )
                      : setCycle((n) => n + 1)
                  }
                >
                  <RefreshCw size={16} className={busy ? 'spin' : ''} />
                </button>
              </div>
            )}
          </div>
          {scenario === 'offline' && (
            <div className="warning" role="alert">
              <CircleAlert size={18} />
              갱신 실패 · 연결 중단 {elapsed}초 경과{' '}
              {data && '· 이전 결과 표시 중'}
              <button onClick={() => configure(project, role, 'normal')}>
                연결 복원
              </button>
            </div>
          )}
          {expired ? (
            <div className="panel empty">
              모의 세션이 만료되었습니다.
              <button
                className="primary"
                onClick={() => configure(project, role, 'normal')}
              >
                다시 로그인
              </button>
            </div>
          ) : control && !operator ? (
            <div className="panel empty">
              운영 화면에 접근할 권한이 없습니다.
            </div>
          ) : !data ? (
            <div className="panel empty" role="status">
              {scenario === 'offline'
                ? '서비스 상태를 가져오지 못했습니다.'
                : '서비스 정보를 불러오는 중입니다.'}
            </div>
          ) : !data.items.length ? (
            <div className="panel empty">
              <Server />
              등록된 서비스가 없습니다. 다른 프로젝트를 선택하세요.
            </div>
          ) : path === '/' ? (
            <Home data={data} operator={operator} />
          ) : path === assistant ? (
            <Assistant project={project} operator={operator} />
          ) : path === center ? (
            <Center items={data.items} />
          ) : service ? (
            <Detail
              key={service.id}
              role={role}
              s={service}
              {...info[service.id]}
              history={historyFor(service, role)}
              logEntries={logsFor(service, role)}
            />
          ) : (
            <div className="panel empty">
              요청한 항목을 찾을 수 없습니다.
              <button className="link" onClick={() => move('/')}>
                홈으로
              </button>
            </div>
          )}
        </div>
      </main>
      {notice && (
        <div role="status" className="toast">
          <Check size={16} />
          {notice}
        </div>
      )}
      <dialog ref={settings} aria-labelledby="settingsTitle">
        <form
          key={role + project + scenario}
          onSubmit={(e) => {
            e.preventDefault()
            const f = new FormData(e.currentTarget)
            configure(
              f.get('project') as Project,
              f.get('role') as Role,
              f.get('state') as Scenario,
            )
          }}
        >
          <div className="panel-head">
            <h2 id="settingsTitle">모의 설정</h2>
            <button
              type="button"
              aria-label="설정 닫기"
              onClick={() => settings.current?.close()}
            >
              <X size={20} />
            </button>
          </div>
          <p>
            예제 시각에 고정된 데이터를 사용합니다. 설정은 실제 서비스에 영향을
            주지 않습니다.
          </p>
          <label>
            프로젝트
            <select name="project" defaultValue={project}>
              {options}
            </select>
          </label>
          <label>
            사용자 역할
            <select name="role" defaultValue={role}>
              {Object.entries(roles).map(([k, v]) => (
                <option key={k} value={k}>
                  {v}
                </option>
              ))}
            </select>
          </label>
          <label>
            조회 시나리오
            <select name="state" defaultValue={scenario}>
              {Object.entries(situations).map(([k, v]) => (
                <option key={k} value={k}>
                  {v}
                </option>
              ))}
            </select>
          </label>
          <button className="primary">설정 적용</button>
        </form>
      </dialog>
    </>
  )
}
createRoot(document.getElementById('root')!).render(<App />)
