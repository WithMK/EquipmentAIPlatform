import { useState } from 'react'
import {
  ArrowLeft,
  ArrowUpRight,
  CheckCircle2,
  ChevronRight,
  CircleAlert,
  Cpu,
  Database,
  GitFork,
  Layers,
  Monitor,
  Search,
  Server,
  ShieldCheck,
  SquareTerminal,
  TriangleAlert,
  Workflow,
  X,
} from 'lucide-react'
import {
  group,
  groups,
  totals,
  filter,
  statusText,
  liveText,
  readyText,
  time,
  scopeText,
  permits,
  type Service,
  type Role,
} from './model'
import { back, go, center, useRoute } from '../portal/src/navigation'

const symbols: Record<string, typeof Server> = {
  hermes: Workflow,
  model: Cpu,
  cm: Layers,
  rag: Database,
  studio: Monitor,
  'test-worker': SquareTerminal,
}
const countIcons = {
  all: Server,
  alert: CircleAlert,
  check: TriangleAlert,
  good: CheckCircle2,
}
export function ServiceName({ s }: { s: Service }) {
  const Icon = symbols[s.id] || Server
  return (
    <span className="service-name">
      <span className={'symbol ' + s.id}>
        <Icon size={19} />
      </span>
      {s.name}
    </span>
  )
}
function Badge({ s }: { s: Service }) {
  return (
    <span className={'badge ' + group(s.status) + ' ' + s.status}>
      <i />
      {statusText[s.status]}
    </span>
  )
}
export function Summary({ items }: { items: Service[] }) {
  const counts = totals(items)
  const end = (counts.alert / items.length) * 100
  const middle = ((counts.alert + counts.check) / items.length) * 100
  return (
    <article className="panel summary">
      <h2>상태 요약</h2>
      <div
        className="ring"
        style={{
          background:
            'conic-gradient(#ee625e 0 ' +
            end +
            '%,#f5b540 ' +
            end +
            '% ' +
            middle +
            '%,#18b78f ' +
            middle +
            '% 100%)',
        }}
      >
        <div>
          <b>{items.length}</b>
          <small>전체 서비스</small>
        </div>
      </div>
      {(['alert', 'check', 'good'] as const).map((k) => (
        <button
          key={k}
          className={'legend ' + k}
          onClick={() => go(center + '?state=' + k)}
        >
          <i />
          {groups[k]}
          <b>{counts[k]}</b>
          <ChevronRight size={15} />
        </button>
      ))}
    </article>
  )
}
export function ServiceTable({
  items,
  compact = false,
}: {
  items: Service[]
  compact?: boolean
}) {
  return (
    <div className={'table-wrap' + (compact ? ' compact' : '')}>
      <table aria-label="서비스 상태">
        <thead>
          <tr>
            <th>서비스명</th>
            <th>종합 상태</th>
            {!compact && (
              <>
                <th className="wide">생존</th>
                <th className="wide">업무 준비</th>
              </>
            )}
            <th className="wide">응답 시간</th>
            <th className="last">최근 점검 성공</th>
            <th aria-label="상세" />
          </tr>
        </thead>
        <tbody>
          {items.map((s) => {
            const open = () => {
              document
                .getElementById('service-' + s.id)
                ?.focus({ preventScroll: true })
              go(center + '/' + s.id)
            }
            return (
              <tr key={s.id} onClick={open}>
                <td>
                  <button
                    className="row-link"
                    id={'service-' + s.id}
                    onClick={(e) => {
                      e.stopPropagation()
                      open()
                    }}
                  >
                    <ServiceName s={s} />
                  </button>
                </td>
                <td>
                  <Badge s={s} />
                </td>
                {!compact && (
                  <>
                    <td className="wide">{liveText[s.live]}</td>
                    <td className="wide">{readyText[s.ready]}</td>
                  </>
                )}
                <td className="wide">
                  {s.latency_ms === null
                    ? '—'
                    : s.latency_ms.toLocaleString('ko-KR') + ' ms'}
                </td>
                <td className="last">{time(s.last_ok_at)}</td>
                <td>
                  <ChevronRight size={16} />
                </td>
              </tr>
            )
          })}
        </tbody>
      </table>
    </div>
  )
}
export function Overview({ items }: { items: Service[] }) {
  return (
    <div className="overview">
      <article className="panel">
        <div className="panel-head">
          <h2>서비스 현황</h2>
          <button className="link" onClick={() => go(center)}>
            전체 보기 <ArrowUpRight size={16} />
          </button>
        </div>
        <ServiceTable items={items} compact />
      </article>
      <Summary items={items} />
    </div>
  )
}
export function Center({ items }: { items: Service[] }) {
  const { params } = useRoute()
  const q = params.get('q') || '',
    raw = params.get('state') || 'all'
  const state =
    Object.hasOwn(groups, raw) || Object.hasOwn(statusText, raw) ? raw : 'all'
  const counts = totals(items),
    rows = filter(items, q, state)
  function set(search: string, key: string) {
    const next = new URLSearchParams()
    if (search) next.set('q', search)
    if (key !== 'all') next.set('state', key)
    go(center + (next.size ? '?' + next : ''), true)
  }
  return (
    <>
      <div className="counts">
        {(Object.keys(groups) as Array<keyof typeof groups>).map((k) => {
          const Icon = countIcons[k]
          return (
            <button
              key={k}
              className={'panel count ' + k}
              aria-pressed={state === k}
              onClick={() => set(q, k)}
            >
              <span className="symbol">
                <Icon size={21} />
              </span>
              <span>{groups[k]}</span>
              <b>{counts[k]}</b>
            </button>
          )
        })}
      </div>
      <article className="panel">
        <div className="panel-head controls">
          <h2>
            서비스 목록 <small>{rows.length}건</small>
          </h2>
          <div className="tools">
            <label className="search">
              <Search size={17} />
              <input
                type="search"
                value={q}
                onChange={(e) => set(e.target.value, state)}
                placeholder="서비스 검색"
                aria-label="서비스 검색"
              />
              {q && (
                <button
                  aria-label="검색어 지우기"
                  onClick={() => set('', state)}
                >
                  <X size={16} />
                </button>
              )}
            </label>
            <select
              aria-label="상태 필터"
              value={state}
              onChange={(e) => set(q, e.target.value)}
            >
              <option value="all">모든 상태</option>
              <optgroup label="분류">
                <option value="alert">조치 필요</option>
                <option value="check">확인 필요</option>
                <option value="good">정상</option>
              </optgroup>
              <optgroup label="종합 상태">
                {Object.entries(statusText)
                  .filter(([k]) => k !== 'ready')
                  .map(([k, v]) => (
                    <option key={k} value={k}>
                      {v}
                    </option>
                  ))}
              </optgroup>
            </select>
          </div>
        </div>
        {rows.length ? (
          <ServiceTable items={rows} />
        ) : (
          <div className="empty">
            <Search />
            검색 조건과 일치하는 서비스가 없습니다.
            <button className="link" onClick={() => set('', 'all')}>
              필터 초기화
            </button>
          </div>
        )}
      </article>
      <p className="footnote">
        <ShieldCheck size={16} /> 점검 결과는 명시된 검사 범위에만 해당합니다.
        서비스 이름을 선택하면 상세 기록을 볼 수 있습니다.
      </p>
    </>
  )
}
type RecordLine = { at: string; message: string; code: string }
export function Detail({
  s,
  role,
  description,
  advice,
  job,
  history,
  logEntries,
}: {
  s: Service
  role: Role
  description: string
  advice: string
  job: string
  history: RecordLine[]
  logEntries: RecordLine[] | null
}) {
  const [logs, setLogs] = useState(false)
  const canRead = permits(role, 'logs')
  const events = logs && canRead ? logEntries : history
  return (
    <>
      <button className="link back" onClick={back}>
        <ArrowLeft size={16} /> 이전 화면
      </button>
      <article className="panel detail">
        <div className="title-line">
          <h1>
            <ServiceName s={s} />
          </h1>{' '}
          <Badge s={s} />
        </div>
        <h3>{description}</h3>
        <p>{advice}</p>
        <dl>
          {Object.entries({
            '점검 범위': scopeText[s.scope],
            '서버 생존': liveText[s.live],
            '업무 준비': readyText[s.ready],
            '영향 업무': job,
            '배포 버전': s.version || '미제공',
            '최근 점검': time(s.checked_at),
            '최근 점검 성공': time(s.last_ok_at),
            '응답 시간': s.latency_ms === null ? '—' : s.latency_ms + ' ms',
          }).map(([k, v]) => (
            <div key={k}>
              <dt>{k}</dt>
              <dd>{v}</dd>
            </div>
          ))}
        </dl>
      </article>
      <article className="panel">
        <div className="tabs">
          <button aria-pressed={!logs} onClick={() => setLogs(false)}>
            <GitFork size={16} />
            점검 이력
          </button>
          {canRead && (
            <button aria-pressed={logs} onClick={() => setLogs(true)}>
              <SquareTerminal size={17} />
              운영 로그
            </button>
          )}
        </div>
        {!events ? (
          <div className="empty">운영 로그를 지원하지 않는 서비스입니다.</div>
        ) : !events.length ? (
          <div className="empty">
            {logs ? '조회된 로그가 없습니다.' : '아직 점검 이력이 없습니다.'}
          </div>
        ) : (
          events.map((e) => (
            <div className="event" key={e.at + e.code}>
              <time title={e.at}>{time(e.at)}</time>
              <code>{e.code}</code>
              <span>{e.message}</span>
            </div>
          ))
        )}
      </article>
    </>
  )
}
